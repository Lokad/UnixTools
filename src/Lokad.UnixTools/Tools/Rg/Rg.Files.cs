using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools.Rg;

public sealed partial class Rg
{
    // Pending/prepared lists, resolution handles and overlapping list growth.
    private const int DiscoveryEntryMemoryBytes = 768;

    /// <summary>Runs listings or search, stopping at stdout failure or downstream closure.</summary>
    /// <remarks>
    /// Output failures return status 2; ordinary closure preserves earlier input errors.
    /// Discovery feeds bounded snapshot batches to search before requesting later directories.
    /// File-count and size limits apply incrementally; a later failure may follow earlier output.
    /// Started loads are canceled, observed and closed before returning. Owned cleanup cannot
    /// replace an input/output error; unexpected cleanup failures remain visible after success.
    /// </remarks>
    private async Task<int> ExecuteCoreAsync(IShellHost host, ShellDiagnosticWriter diagnostics,
        SearchBudget budget, Action<int>? scanProgress, CancellationToken cancellationToken)
    {
        var paths = _paths.Count == 0 ? [_defaultPath] : _paths;
        var hadError = false;
        var output = DescriptorWriteResult.Open;

        async Task<bool> ReportInputErrorAsync(ResolvedPath path, OperationError? error)
        {
            hadError = true;
            await ReportFileErrorAsync(diagnostics, ShellToolErrors.FormatPathError("rg", path.Display, error), cancellationToken)
                .ConfigureAwait(false);
            if (!diagnostics.CanWriteTo(_stdOut))
                output = diagnostics.Result;
            return output.CanAcceptMore;
        }

        async Task<int> ExecuteListFilesAsync()
        {
            await VisitInputsAsync(paths, WriteFilesAsync, reportMissingPath: false).ConfigureAwait(false);
            return output.IsError || hadError ? 2 : 0;

            async Task<bool> WriteFilesAsync(IReadOnlyList<DiscoveredFile> files)
            {
                foreach (var file in files)
                {
                    if (file.Resolution?.Error is { } error)
                    {
                        if (!await ReportInputErrorAsync(file.Path, error).ConfigureAwait(false))
                            return false;
                        continue;
                    }
                    output = await WriteFileNameAsync(host, file.Path.Display, budget, cancellationToken).ConfigureAwait(false);
                    if (!output.CanAcceptMore)
                        return false;
                }
                return true;
            }
        }

        async Task<int> ExecuteSearchAsync(PatternSet patternSet)
        {
            // Read one line at a time so an early match leaves borrowed stdin positioned
            // for the next command. The reserved input can also be supplied by the host.
            using var input = new EncodingLineReader(_inputEncoding, host, _stdIn, gzip: false, budget.MemoryBudget);
            using var reader = new AsyncLineReader(input.ReadLinesAsync, cancellationToken, batchSize: 1, budget.MemoryBudget);
            var implicitStandardInput = _paths.Count == 0 && (_stdIn != FileDescriptor.StdIn
                || !await reader.ReachedEof().ConfigureAwait(false) || input.HadReadError);
            var searchedStandardInput = false;
            var anyMatch = false;
            var groups = new ContextGroups();
            var fileCount = 0;

            for (var pathIndex = 0; pathIndex < paths.Count;)
            {
                if (implicitStandardInput || IsStandardInput(paths[pathIndex]))
                {
                    pathIndex++;
                    if (searchedStandardInput)
                        continue;

                    searchedStandardInput = true;
                    Accept(await SearchStandardInputAsync().ConfigureAwait(false));
                }
                else
                {
                    // Keep file prefetch within each group, without moving it across stdin.
                    var firstPath = pathIndex;
                    while (pathIndex < paths.Count && !IsStandardInput(paths[pathIndex]))
                        pathIndex++;
                    var roots = paths.Skip(firstPath).Take(pathIndex - firstPath).ToArray();
                    if (!await VisitInputsAsync(roots, SearchBatchAsync, reportMissingPath: true).ConfigureAwait(false))
                        break;
                }

                if (!CanContinue())
                    break;
            }

            if (!output.CanAcceptMore)
                return output.IsError || hadError ? 2 : 0;
            return hadError ? 2 : anyMatch ? 0 : 1;

            bool CanContinue() => output.CanAcceptMore && !(_args.Quiet && anyMatch);

            void Accept(SearchOutcome search)
            {
                anyMatch |= search.Matched;
                hadError |= search.HadError;
                output = search.Output;
            }

            // Admit bounded batches of the versions selected during discovery. Search an admitted
            // prefix before reporting a later limit or capture failure; early completion can skip it.
            async Task<bool> SearchBatchAsync(IReadOnlyList<DiscoveredFile> files)
            {
                var preparedInputs = new List<SearchInput>(files.Count);
                foreach (var discovered in files)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var file = discovered.Path;
                    var resolution = discovered.Resolution ?? throw new InvalidOperationException("Search file was not resolved.");
                    if (resolution.Snapshot is null && !discovered.IsExplicitFifo)
                    {
                        if (await SearchPreparedAsync().ConfigureAwait(false))
                            await ReportInputErrorAsync(file, resolution.Error).ConfigureAwait(false);
                        return false;
                    }

                    if (_options.RgMaxSearchFiles is { } maximum && fileCount >= maximum)
                    {
                        if (await SearchPreparedAsync().ConfigureAwait(false))
                        {
                            hadError = true;
                            var unit = maximum == 1 ? "file" : "files";
                            var error = Utf8Text.Encode($"rg: this search would open and read over {maximum} {unit}\n");
                            await diagnostics.WriteAsync(error, cancellationToken).ConfigureAwait(false);
                        }
                        return false;
                    }

                    fileCount++;
                    // A FIFO has no snapshot; it opens once in operand order during search.
                    preparedInputs.Add(new SearchInput(file, resolution));
                }
                return await SearchPreparedAsync().ConfigureAwait(false);

                async Task<bool> SearchPreparedAsync()
                {
                    if (preparedInputs.Count > 0)
                        Accept(await SearchFilesAsync(host, diagnostics, preparedInputs, patternSet, budget,
                                groups, hadError, cancellationToken)
                            .ConfigureAwait(false));
                    return CanContinue();
                }
            }

            async Task<SearchOutcome> SearchStandardInputAsync()
            {
                var displayPath = _args.WithFilename || _paths.Count > 1
                    ? StandardInputName
                    : ReadOnlyMemory<byte>.Empty;
                return await SearchReaderAsync(host, diagnostics, input, reader, displayPath, patternSet, budget,
                    groups, searchAsBinary: false, cancellationToken).ConfigureAwait(false);
            }
        }

        // Failed pattern files stop before search with status 2; partial patterns are unused.
        // --no-messages suppresses the read diagnostic, while --quiet does not.
        async Task<(PatternSet PatternSet, int ExitCode)> LoadPatternSetAsync()
        {
            // Reserve all inline bytes before reading files, but preserve argument order
            // in the matcher's pattern list: earlier patterns win overlapping matches.
            var loader = new SearchPatternLoader(_inlinePatterns, budget.MemoryBudget);
            var orderedPatterns = new List<ReadOnlyMemory<byte>>(_inlinePatterns.Count);
            var inlineIndex = 0;
            foreach (var file in _patternFiles)
            {
                while (inlineIndex < file.PrecedingInlineCount)
                    orderedPatterns.Add(_inlinePatterns[inlineIndex++]);
                var firstFilePattern = loader.Patterns.Count;
                var path = file.Path;
                var opened = await host.OpenFileAsync(path.Lookup, cancellationToken)
                    .ConfigureAwait(false);
                if (opened.FileDescriptor is not { } descriptor)
                {
                    await ReportFileErrorAsync(
                            diagnostics,
                            ShellToolErrors.FormatPathError("rg", path.Display, opened.Error),
                            cancellationToken)
                        .ConfigureAwait(false);
                    return (PatternSet.Empty, 2);
                }

                OperationError? closeError = null;
                var failed = false;
                try
                {
                    if (await loader.ReadFileAsync(host, descriptor, cancellationToken).ConfigureAwait(false) is { } error)
                    {
                        failed = true;
                        await ReportFileErrorAsync(
                                diagnostics,
                                ShellToolErrors.FormatPathError("rg", path.Display, error),
                                cancellationToken)
                            .ConfigureAwait(false);
                        return (PatternSet.Empty, 2);
                    }
                }
                catch
                {
                    failed = true;
                    throw;
                }
                finally
                {
                    // Await terminal cleanup without replacing an earlier failure.
                    // Close exceptions propagate only when no read/limit failure or exception is pending.
                    var closeResult = await ShellDescriptorCleanup.CloseAsync(host, descriptor, earlierException: null)
                        .ConfigureAwait(false);
                    if (!failed)
                    {
                        closeResult.Exception?.Throw();
                        closeError = closeResult.Error;
                    }
                }
                if (closeError is { } closeFailure)
                {
                    await ReportFileErrorAsync(diagnostics, ShellToolErrors.FormatPathError("rg", path.Display, closeFailure), cancellationToken).ConfigureAwait(false);
                    return (PatternSet.Empty, 2);
                }
                for (var index = firstFilePattern; index < loader.Patterns.Count; index++)
                    orderedPatterns.Add(loader.Patterns[index]);
            }
            while (inlineIndex < _inlinePatterns.Count)
                orderedPatterns.Add(_inlinePatterns[inlineIndex++]);

            loader.ReserveCompilation();
            var patternSetBuild = PatternSet.Build(orderedPatterns, _args, _options.SearchRegexEngine,
                budget.MemoryBudget, scanProgress, cancellationToken);
            if (!patternSetBuild.Success)
            {
                await diagnostics.WriteAsync(patternSetBuild.Error, cancellationToken).ConfigureAwait(false);
                return (PatternSet.Empty, 2);
            }

            return (patternSetBuild.PatternSet, 0);
        }

        if (_args.ListFiles)
            return await ExecuteListFilesAsync().ConfigureAwait(false);

        var patternSetLoad = await LoadPatternSetAsync().ConfigureAwait(false);
        if (patternSetLoad.ExitCode != 0)
            return patternSetLoad.ExitCode;

        using var patternSet = patternSetLoad.PatternSet;
        if (_args.MaxMatches == 0)
            return 1;
        return await ExecuteSearchAsync(patternSet).ConfigureAwait(false);

        static bool IsStandardInput(ResolvedPath path) => path.Display.Span.SequenceEqual("-"u8);

        async Task<bool> VisitInputsAsync(
            IReadOnlyList<ResolvedPath> roots, Func<IReadOnlyList<DiscoveredFile>, Task<bool>> onFiles, bool reportMissingPath)
        {
            const int ResolutionBatchSize = FileSnapshotBatch.MaximumFiles;
            using var pendingMemory = new MemoryCapacity(budget.MemoryBudget, 0);
            var pending = new FileSnapshotBatch(
                NeedsFileSnapshots ? FileSnapshotRequest.Capture : FileSnapshotRequest.None,
                async unresolved => await host.ResolvePathsAsync(unresolved,
                    FilePathInfoRequest.KindOnly, FileSnapshotRequest.Capture, cancellationToken).ConfigureAwait(false),
                VisitBatchAsync, pendingMemory, cancellationToken);
            for (var offset = 0; offset < roots.Count; offset += ResolutionBatchSize)
            {
                var batch = roots.Skip(offset).Take(ResolutionBatchSize).ToArray();
                var resolvedRoots = await host.ResolvePathsAsync(batch.Select(root => root.Lookup).ToArray(),
                    FilePathInfoRequest.KindOnly, NeedsFileSnapshots
                        ? FileSnapshotRequest.Capture : FileSnapshotRequest.None, cancellationToken).ConfigureAwait(false);
                for (var index = 0; index < batch.Length; index++)
                {
                    if (!await VisitRootAsync(batch[index], resolvedRoots[index]).ConfigureAwait(false))
                        return false;
                }
                // Finish this batch before another metadata request can fail or be cancelled.
                if (!await pending.FlushAsync().ConfigureAwait(false))
                    return false;
            }
            return true;

            async Task<bool> VisitRootAsync(ResolvedPath path, FilePathResolutionResult info)
            {
                if (info.Error is null && info.Info.Kind == FilePathKind.File)
                    // Explicit search operands bypass traversal filters, including globs and hidden names.
                    return await pending.AddAsync(path, info.File).ConfigureAwait(false);

                if (!await pending.FlushAsync().ConfigureAwait(false))
                    return false;
                if (info.Error is { } lookupError)
                    return await ReportInputErrorAsync(path, lookupError).ConfigureAwait(false);
                var kind = info.Info.Kind;
                if (kind == FilePathKind.Missing)
                    return !reportMissingPath || await ReportInputErrorAsync(path, error: null).ConfigureAwait(false);

                // Keep a live stream outside the speculative window. In particular, a later
                // buffered match must not cause a quiet search to skip an earlier FIFO.
                if (kind == FilePathKind.Fifo && !_args.ListFiles)
                    return await onFiles([new DiscoveredFile(path, info.File) { IsExplicitFifo = info.File is { IsFifo: true } }])
                        .ConfigureAwait(false);
                if (kind != FilePathKind.Directory)
                    return await ReportInputErrorAsync(path, new OperationError("Not a regular file\n")).ConfigureAwait(false);

                return await TraverseDirectoryAsync(
                        host,
                        path,
                        await host.ListDirectoryAsync(path.Lookup, DirectoryMetadataRequest.None, ListingSnapshots,
                            _args.Quiet ? DirectoryAccessPattern.SingleDirectory : DirectoryAccessPattern.RecursiveTraversal,
                            cancellationToken).ConfigureAwait(false),
                        async (filePath, snapshot) =>
                        {
                            return await pending.AddAsync(filePath,
                                snapshot is { } file ? FileSnapshotResult.Success(file) : null).ConfigureAwait(false);
                        },
                        ReportInputErrorAsync, pending.FlushAsync,
                        budget, pendingMemory,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            Task<bool> VisitBatchAsync(List<DiscoveredFile> batch)
            {
                if (_maxFileSize is { } maximum)
                    batch.RemoveAll(file => file.Resolution?.Snapshot?.Size > maximum.Bytes);
                return onFiles(batch);
            }
        }
    }

    private bool NeedsFileSnapshots => !_args.ListFiles || _maxFileSize.HasValue;

    private DirectorySnapshotRequest ListingSnapshots => NeedsFileSnapshots
        ? DirectorySnapshotRequest.CaptureAvailable : DirectorySnapshotRequest.None;

    private async Task<bool> TraverseDirectoryAsync(
        IShellHost host,
        ResolvedPath path,
        DirectoryListingResult listing,
        Func<ResolvedPath, FileSnapshot?, Task<bool>> onFile,
        Func<ResolvedPath, OperationError?, Task<bool>> onError,
        Func<Task<bool>> flushFiles,
        SearchBudget budget,
        MemoryCapacity pendingMemory,
        CancellationToken cancellationToken)
    {
        if (listing.Error is { } error)
        {
            if (!await flushFiles().ConfigureAwait(false) || !await onError(path, error).ConfigureAwait(false))
                return false;
            if (!listing.HasListing)
                return true;
        }
        var keepGoing = true;
        using var directoryMemory = new MemoryCapacity(budget.MemoryBudget, 0);
        var globDirectory = GetGlobDirectoryPath(path.Absolute);
        await foreach (var (entry, childPath, childListing) in ListEntriesAsync().ConfigureAwait(false))
        {
            if (childListing is { } directoryListing)
            {
                if (!await TraverseDirectoryAsync(
                        host,
                        childPath,
                        directoryListing,
                        onFile,
                        onError, flushFiles,
                        budget, pendingMemory,
                        cancellationToken)
                    .ConfigureAwait(false))
                    return false;

                continue;
            }

            if (!await onFile(childPath, entry.Snapshot).ConfigureAwait(false))
                return false;
        }

        return keepGoing;

        ReadOnlyMemory<byte> GetGlobDirectoryPath(ShellPath directory)
        {
            if (!_hasPathGlobs)
                return ReadOnlyMemory<byte>.Empty;
            var path = directory.Path;
            var root = _defaultPath.Absolute.Path;
            var commonEnd = 0;
            var position = 1;
            while (position <= Math.Min(path.Length, root.Length))
            {
                var pathEnd = path.IndexOf('/', position);
                if (pathEnd < 0) pathEnd = path.Length;
                var rootEnd = root.IndexOf('/', position);
                if (rootEnd < 0) rootEnd = root.Length;
                if (!path.AsSpan(position, pathEnd - position).SequenceEqual(root.AsSpan(position, rootEnd - position)))
                    break;
                commonEnd = pathEnd;
                position = pathEnd + 1;
            }
            var targetStart = Math.Min(commonEnd + 1, path.Length);
            var rootStart = Math.Min(commonEnd + 1, root.Length);
            var parents = rootStart < root.Length ? 1 + root.AsSpan(rootStart).Count('/') : 0;
            var relative = new StringBuilder();
            for (var i = 0; i < parents; i++)
                relative.Append("../");
            relative.Append(path.AsSpan(targetStart));
            return Utf8Text.Encode(relative.ToString().TrimEnd('/'));
        }

        // Batch consecutive directory siblings, preserving depth-first file visits and diagnostics.
        // Drain before another host listing request; keep batches across already-listed siblings.
        async IAsyncEnumerable<(DirectoryEntry Entry, ResolvedPath Path, DirectoryListingResult? Listing)> ListEntriesAsync()
        {
            const int MaximumDirectories = 32;
            for (var index = 0; index < listing.Entries.Count;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var next = listing.Entries[index];
                if (!next.HasValidName)
                {
                    index++;
                    if (next.IsDot)
                        continue;
                    if (!await flushFiles().ConfigureAwait(false) ||
                        !await onError(path, DirectoryEntry.InvalidName).ConfigureAwait(false))
                    {
                        keepGoing = false;
                        yield break;
                    }
                    continue;
                }
                if (!next.IsDirectory)
                {
                    var entry = listing.Entries[index++];
                    if (ShouldIncludeEntry(globDirectory, entry, cancellationToken)
                        && TryChild(entry.Name, pendingMemory, out var child))
                        yield return (entry, child, null);
                    continue;
                }

                directoryMemory.Resize(0);
                var directories = new List<(DirectoryEntry Entry, ResolvedPath Path)>();
                while (index < listing.Entries.Count && listing.Entries[index].IsDirectory
                    && directories.Count < MaximumDirectories && listing.Entries[index].HasValidName)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var entry = listing.Entries[index++];
                    if (!ShouldIncludeEntry(globDirectory, entry, cancellationToken))
                        continue;
                    if (TryChild(entry.Name, directoryMemory, out var child))
                    {
                        directoryMemory.Grow(DiscoveryEntryMemoryBytes);
                        directories.Add((entry, child));
                    }
                }
                if (directories.Count == 0)
                    continue;
                if (!await flushFiles().ConfigureAwait(false))
                {
                    keepGoing = false;
                    yield break;
                }
                var listings = await host.ListDirectoriesAsync(
                    directories.Select(directory => directory.Path.Lookup).ToArray(), DirectoryMetadataRequest.None, ListingSnapshots,
                    DirectoryAccessPattern.SingleDirectory,
                    cancellationToken).ConfigureAwait(false);
                for (var i = 0; i < directories.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    yield return (directories[i].Entry, directories[i].Path, listings[i]);
                }
            }

            bool TryChild(string name, MemoryCapacity memory, out ResolvedPath child)
            {
                var previous = memory.Bytes;
                memory.Grow(path.EstimateMemoryBytes(checked(Encoding.UTF8.GetByteCount(name) + 1)));
                if (path.TryChild(name, out child))
                    return true;
                memory.Resize(previous);
                return false;
            }
        }
    }

}
