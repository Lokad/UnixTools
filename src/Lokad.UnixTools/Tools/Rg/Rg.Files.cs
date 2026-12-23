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
using static Lokad.UnixTools.Tools.IgnoreFiles;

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
        var types = new List<PathGlob>();
        if (_typeOptions.Count > 0 || _args.ListTypes)
        {
            if (BuildTypes(budget, types, cancellationToken, out var definitions) is { } problem)
            {
                await diagnostics.WriteAsync($"rg: {problem}\n", cancellationToken).ConfigureAwait(false);
                return 2;
            }
            if (_args.ListTypes)
                return await WriteTypesAsync(host, definitions, budget, cancellationToken).ConfigureAwait(false);
        }

        var rules = new List<PathGlob>();
        if (BuildGlobs(budget, rules, cancellationToken) is { } globError)
        {
            await diagnostics.WriteAsync($"rg: {globError}\n", cancellationToken).ConfigureAwait(false);
            return 2;
        }

        // User-supplied files are explicit host operands. Never probe ancestors of
        // a search root or consult process-wide ignore locations.
        var extra = new List<PathGlob>();
        if (!_args.NoIgnoreFiles)
        {
            foreach (var name in _args.IgnoreFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!PathResolution.TryResolveArgument(name, _defaultPath.Absolute, out var file))
                {
                    await ReportFileErrorAsync(diagnostics, "rg: invalid ignore file path\n"u8.ToArray(), cancellationToken)
                        .ConfigureAwait(false);
                    return 2;
                }
                var (ignored, failure) = await LoadIgnoreFileAsync(host, file, null, ignoreCase: false,
                    budget.MemoryBudget, cancellationToken)
                    .ConfigureAwait(false);
                if (failure is { } error)
                {
                    if (_args.NoIgnoreMessages && error.Kind == OperationErrorKind.NotFound)
                        continue;
                    await ReportFileErrorAsync(diagnostics, ShellToolErrors.FormatPathError("rg", file.Display, error),
                        cancellationToken).ConfigureAwait(false);
                    if (error.Kind != OperationErrorKind.NotFound || diagnostics.Result.IsError)
                        return 2;
                    if (!diagnostics.CanWriteTo(_stdOut))
                        return 0;
                    continue;
                }
                extra.AddRange(ignored);
            }
        }
        var globs = new GlobRules(rules, extra, types);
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
            var listed = false;
            for (var index = 0; index < paths.Count && output.CanAcceptMore;)
            {
                if (IsStandardInput(paths[index]))
                {
                    listed = true;
                    if (QuietSearch)
                        return 0;
                    output = await WriteFileNameAsync(host, StandardInputName, budget, cancellationToken).ConfigureAwait(false);
                    index++;
                    continue;
                }
                var first = index++;
                while (index < paths.Count && !IsStandardInput(paths[index]))
                    index++;
                var roots = first == 0 && index == paths.Count ? paths : paths.Skip(first).Take(index - first).ToArray();
                if (!await VisitInputsAsync(roots, WriteFilesAsync).ConfigureAwait(false))
                    break;
            }
            if (QuietSearch && listed)
                return 0;
            return output.IsError || hadError ? 2 : listed ? 0 : 1;

            async Task<bool> WriteFilesAsync(IReadOnlyList<DiscoveredFile> files)
            {
                ShellOutputBuffer? batch = null;
                foreach (var file in files)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (file.Resolution?.Error is { } error)
                    {
                        if (!await FlushBatchAsync().ConfigureAwait(false) ||
                            !await ReportInputErrorAsync(file.Path, error).ConfigureAwait(false))
                            return false;
                        continue;
                    }
                    listed = true;
                    if (QuietSearch)
                        return false;
                    // Group already discovered names. Explicit operands, diagnostics
                    // and the next host lookup must see the previous write outcome.
                    if (file.OperandKind == null && !Color && _separators.Path is null or (byte)'/')
                    {
                        batch ??= budget.GetOutput(host, _stdOut, cancellationToken);
                        if (batch.TryWriteRecord(file.Path.Display.Span, _args.Null ? (byte)0 : (byte)'\n'))
                            continue;
                    }
                    if (!await FlushBatchAsync().ConfigureAwait(false))
                        return false;
                    output = await WriteFileNameAsync(host, file.Path.Display, budget, cancellationToken).ConfigureAwait(false);
                    if (!output.CanAcceptMore)
                        return false;
                }
                return await FlushBatchAsync().ConfigureAwait(false);

                async ValueTask<bool> FlushBatchAsync()
                {
                    if (batch != null)
                    {
                        await batch.FlushAsync().ConfigureAwait(false);
                        output = batch.Result;
                    }
                    return output.CanAcceptMore;
                }
            }
        }

        async Task<int> ExecuteSearchAsync(PatternSet patternSet)
        {
            // Read one line at a time so an early match leaves borrowed stdin positioned
            // for the next command. The reserved input can also be supplied by the host.
            using var input = new EncodingLineReader(_inputEncoding, host, _stdIn, gzip: false, _args.MaxBytes, budget.MemoryBudget);
            using var reader = new SearchRecords(input, _args, SearchSource.StandardInput, budget.MemoryBudget, cancellationToken);
            var implicitStandardInput = _paths.Count == 0 && !_args.PatternFiles.Contains("-")
                && (_args.MaxBytes == 0 || _stdIn != FileDescriptor.StdIn
                || !await reader.ReachedEof().ConfigureAwait(false) || input.HadReadError);
            var anyMatch = false;
            var groups = new SearchOutput(_args.JsonOutput
                ? new JsonEvents(_args, _replacement, host, _stdOut, budget, cancellationToken) : null,
                _args.Stats ? new TextStatistics() : null);
            var fileCount = 0;

            for (var pathIndex = 0; pathIndex < paths.Count;)
            {
                if (implicitStandardInput || IsStandardInput(paths[pathIndex]))
                {
                    pathIndex++;
                    Accept(await SearchStandardInputAsync().ConfigureAwait(false));
                }
                else
                {
                    // Keep file prefetch within each group, without moving it across stdin.
                    var firstPath = pathIndex;
                    while (pathIndex < paths.Count && !IsStandardInput(paths[pathIndex]))
                        pathIndex++;
                    var roots = paths.Skip(firstPath).Take(pathIndex - firstPath).ToArray();
                    if (!await VisitInputsAsync(roots, SearchBatchAsync).ConfigureAwait(false))
                        break;
                }

                if (!CanContinue())
                    break;
            }

            if (output.CanAcceptMore && groups.Events is { } events)
                output = await events.WriteSummaryAsync().ConfigureAwait(false);
            else if (output.CanAcceptMore && groups.Stats is { } stats)
                output = await stats.WriteAsync(budget.GetOutput(host, _stdOut, cancellationToken)).ConfigureAwait(false);
            if (!output.CanAcceptMore)
                return output.IsError || hadError ? 2 : 0;
            return hadError ? 2 : anyMatch ? 0 : 1;

            bool CanContinue() => output.CanAcceptMore && !(StopOnFirstFile && anyMatch);

            void Accept(SearchOutcome search)
            {
                anyMatch |= search.Matched;
                // Only errors preceding the winning input are superseded by -q.
                hadError = search.HadError || hadError && !(StopOnFirstFile && search.Matched);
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
                    var name = DescribeInput(file.Display, fromDirectory: discovered.OperandKind is null);
                    preparedInputs.Add(new SearchInput(file, resolution, name));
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
                return await SearchReaderAsync(host, diagnostics, input, reader,
                    DescribeInput(StandardInputName, fromDirectory: false), patternSet, budget, groups, searchAsBinary: false, cancellationToken).ConfigureAwait(false);
            }
        }

        // Failed pattern files stop before search with status 2; partial patterns are unused.
        // --no-messages suppresses the read diagnostic, while --quiet does not.
        async Task<(PatternSet PatternSet, int ExitCode)> LoadPatternSetAsync()
        {
            var loader = new SearchPatternLoader(budget.MemoryBudget);
            if (await loader.LoadAsync(host, _stdIn, _inlinePatterns, _patternFiles, splitInline: false, cancellationToken)
                    .ConfigureAwait(false) is { } failure)
            {
                await ReportFileErrorAsync(diagnostics,
                        ShellToolErrors.FormatPathError("rg", failure.Path.Display, failure.Error), cancellationToken)
                    .ConfigureAwait(false);
                return (PatternSet.Empty, 2);
            }
            var orderedPatterns = loader.ReserveCompilation();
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
        {
            var status = await ExecuteListFilesAsync().ConfigureAwait(false);
            return diagnostics.Result.IsError ? 2 : status;
        }

        var patternSetLoad = await LoadPatternSetAsync().ConfigureAwait(false);
        if (patternSetLoad.ExitCode != 0)
            return patternSetLoad.ExitCode;

        using var patternSet = patternSetLoad.PatternSet;
        if (_args.MaxMatches == 0)
            return 1;
        var result = await ExecuteSearchAsync(patternSet).ConfigureAwait(false);
        return diagnostics.Result.IsError ? 2 : result;

        static bool IsStandardInput(ResolvedPath path) => path.Display.Span.SequenceEqual("-"u8);

        async Task<bool> VisitInputsAsync(
            IReadOnlyList<ResolvedPath> roots, Func<IReadOnlyList<DiscoveredFile>, Task<bool>> onFiles)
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
                    _args.Follow ? FilePathInfoRequest.Metadata : FilePathInfoRequest.KindOnly, !_args.ListFiles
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
                {
                    // Explicit operands bypass traversal filters, including the size limit.
                    var file = new DiscoveredFile(path, info.File) { OperandKind = FilePathKind.File };
                    if (_args.ListFiles && _maxFileSize.HasValue)
                        return await pending.FlushAsync().ConfigureAwait(false) && await onFiles([file]).ConfigureAwait(false);
                    return await pending.AddAsync(file).ConfigureAwait(false);
                }

                if (!await pending.FlushAsync().ConfigureAwait(false))
                    return false;
                if (info.Error is { } lookupError)
                    return await ReportInputErrorAsync(path, lookupError).ConfigureAwait(false);
                var kind = info.Info.Kind;
                if (kind == FilePathKind.Missing)
                    return await ReportInputErrorAsync(path, error: null).ConfigureAwait(false);

                // Keep a live stream outside the speculative window. In particular, a later
                // buffered match must not cause a quiet search to skip an earlier FIFO.
                if (kind == FilePathKind.Fifo && !_args.ListFiles)
                    return await onFiles([new DiscoveredFile(path, info.File) { OperandKind = FilePathKind.Fifo }])
                        .ConfigureAwait(false);
                if (kind != FilePathKind.Directory)
                    return await ReportInputErrorAsync(path, new OperationError("Not a regular file\n")).ConfigureAwait(false);

                if (_args.MaxDepth == 0)
                    return true;

                return await TraverseDirectoryAsync(
                        host,
                        globs,
                        path,
                        depth: 0,
                        inherited: default,
                        _args.Follow ? DirectoryAncestor.Root(info.Info) : null,
                        await host.ListDirectoryAsync(path.Lookup,
                            ListingMetadata, ListingSnapshots,
                            QuietSearch || _args.MaxDepth.HasValue ? DirectoryAccessPattern.SingleDirectory : DirectoryAccessPattern.RecursiveTraversal,
                            cancellationToken).ConfigureAwait(false),
                        pending.AddAsync,
                        ReportInputErrorAsync, pending.FlushAsync,
                        budget, pendingMemory,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            Task<bool> VisitBatchAsync(List<DiscoveredFile> batch)
            {
                if (_maxFileSize is { } maximum)
                    batch.RemoveAll(file => file.OperandKind is null && file.Resolution?.Snapshot?.Size > maximum.Bytes);
                return onFiles(batch);
            }
        }
    }

    private bool NeedsFileSnapshots => !_args.ListFiles || _maxFileSize.HasValue;

    private DirectoryMetadataRequest ListingMetadata =>
        _args.Follow || _order is PathOrder.Oldest or PathOrder.Newest
            ? DirectoryMetadataRequest.Available : DirectoryMetadataRequest.None;

    private DirectorySnapshotRequest ListingSnapshots => NeedsFileSnapshots
        ? DirectorySnapshotRequest.CaptureAvailable : DirectorySnapshotRequest.None;

    private readonly record struct Discovery(ResolvedPath Path, FileSnapshotResult? File,
        DirectoryListingResult? Listing, DirectoryAncestor? Ancestors);

    private async Task<bool> TraverseDirectoryAsync(
        IShellHost host,
        GlobRules globs,
        ResolvedPath path,
        ulong depth,
        IgnoreRules inherited,
        DirectoryAncestor? ancestors,
        DirectoryListingResult listing,
        Func<ResolvedPath, FileSnapshotResult?, Task<bool>> onFile,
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
        using var ignoreMemory = budget.MemoryBudget.CreateScope();
        var ignore = inherited;
        if (!_args.NoIgnore)
        {
            var (loaded, canContinue) = await ReadIgnoreRulesAsync(host, path, listing.Entries, inherited, ignoreMemory,
                flushFiles, onError, cancellationToken).ConfigureAwait(false);
            if (loaded is not { } rules)
                return canContinue;
            ignore = rules;
        }
        using var orderMemory = new MemoryCapacity(budget.MemoryBudget, 0);
        var entries = listing.Entries;
        var order = OrderEntries(entries);
        int EntryIndex(int index) => order?[index] ?? index;
        DirectoryEntry EntryAt(int index) => entries[EntryIndex(index)];
        var keepGoing = true;
        using var directoryMemory = new MemoryCapacity(budget.MemoryBudget, 0);
        var globDirectory = GetGlobDirectoryPath(path.Absolute);
        await foreach (var (childPath, capture, childListing, parents) in ListEntriesAsync().ConfigureAwait(false))
        {
            if (childListing is { } directoryListing)
            {
                if (!await TraverseDirectoryAsync(
                        host,
                        globs,
                        childPath,
                        depth + 1,
                        ignore,
                        parents,
                        directoryListing,
                        onFile,
                        onError, flushFiles,
                        budget, pendingMemory,
                        cancellationToken)
                    .ConfigureAwait(false))
                    return false;

                continue;
            }

            if (!await onFile(childPath, capture).ConfigureAwait(false))
                return false;
        }

        return keepGoing;

        // Sort siblings only. Keep command-line roots in operand order and visit a
        // directory's descendants before the next sibling, even if its name shares a prefix.
        int[]? OrderEntries(IReadOnlyList<DirectoryEntry> source)
        {
            if (_order == PathOrder.Discovery || source.Count < 2)
                return null;

            if (_order is PathOrder.Oldest or PathOrder.Newest)
            {
                if (listing.Metadata is not { } metadata)
                    return null;
                orderMemory.Grow(128L + 24L * source.Count);
                var indices = Enumerable.Range(0, source.Count).ToList();
                indices.SortWithCancellation((left, right) =>
                {
                    var first = metadata[left]?.ModifiedAt;
                    var second = metadata[right]?.ModifiedAt;
                    // Keep equal and unknown times in discovery order. Unknown
                    // entries come last in either direction, without extra lookups.
                    if (first == second)
                        return left.CompareTo(right);
                    if (first == null || second == null)
                        return first == null ? 1 : -1;
                    return _order == PathOrder.Oldest
                        ? first.Value.CompareTo(second.Value) : second.Value.CompareTo(first.Value);
                }, cancellationToken);
                var ordered = indices.ToArray();
                orderMemory.Resize(32L + 4L * ordered.Length);
                return ordered;
            }
            orderMemory.Grow(128L + 112L * source.Count);
            var sorted = new List<(ReadOnlyMemory<byte> Key, int Index)>(source.Count);
            for (var index = 0; index < source.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = source[index].Name ?? string.Empty;
                orderMemory.Grow(Encoding.UTF8.GetByteCount(name));
                sorted.Add((Utf8Text.Encode(name), index));
            }
            sorted.SortWithCancellation((left, right) => _order == PathOrder.Ascending
                ? ByteMemoryComparer.Compare(left.Key.Span, right.Key.Span)
                : ByteMemoryComparer.Compare(right.Key.Span, left.Key.Span), cancellationToken);
            var result = sorted.Select(pair => pair.Index).ToArray();
            orderMemory.Resize(32L + 4L * result.Length);
            return result;
        }

        ReadOnlyMemory<byte> GetGlobDirectoryPath(ShellPath directory)
        {
            if (!globs.HasPaths)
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
        async IAsyncEnumerable<Discovery> ListEntriesAsync()
        {
            const int MaximumDirectories = 32;
            for (var index = 0; index < entries.Count;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var next = EntryAt(index);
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
                if (ancestors != null && next.Kind is FilePathKind.SymbolicLink or FilePathKind.Directory)
                {
                    var listed = listing.Metadata?[EntryIndex(index)];
                    index++;
                    var atLimit = _args.MaxDepth is { } maximum && depth + 1 >= maximum;
                    if (next.IsDirectory && (atLimit || !Include(next)))
                        continue;
                    if (!await flushFiles().ConfigureAwait(false))
                    {
                        keepGoing = false;
                        yield break;
                    }
                    // A link may become a file, in which case pending owns the path.
                    directoryMemory.Resize(0);
                    if (!TryChild(next.Name, directoryMemory, out var child))
                        continue;
                    var result = await ancestors.ResolveChildAsync(host, child, next, listed,
                        NeedsFileSnapshots ? FileSnapshotRequest.Capture : FileSnapshotRequest.None,
                        cancellationToken).ConfigureAwait(false);
                    if (result.Error != null || result.Info.Kind == FilePathKind.Missing)
                    {
                        if (!await onError(child, result.Error).ConfigureAwait(false))
                        {
                            keepGoing = false;
                            yield break;
                        }
                        continue;
                    }
                    if (result.Info.Kind == FilePathKind.File && Include(new DirectoryEntry(next.Name, FilePathKind.File)))
                    {
                        var bytes = directoryMemory.Bytes;
                        directoryMemory.Resize(0);
                        pendingMemory.Grow(bytes);
                        yield return new Discovery(child, result.File, null, null);
                        continue;
                    }
                    if (result.Info.Kind != FilePathKind.Directory ||
                        !next.IsDirectory && !Include(new DirectoryEntry(next.Name, FilePathKind.Directory)))
                        continue;
                    if (ancestors.Descend(next, result.Info) is not { } parents)
                    {
                        if (!await onError(child, new OperationError("File system loop found\n")).ConfigureAwait(false))
                        {
                            keepGoing = false;
                            yield break;
                        }
                        continue;
                    }
                    if (atLimit)
                        continue;
                    var nested = await host.ListDirectoryAsync(child.Lookup, DirectoryMetadataRequest.Available,
                        ListingSnapshots, DirectoryAccessPattern.SingleDirectory, cancellationToken).ConfigureAwait(false);
                    yield return new Discovery(child, null, nested, parents);
                    continue;
                }
                if (!next.IsDirectory)
                {
                    index++;
                    if (Include(next) && TryChild(next.Name, pendingMemory, out var child))
                        yield return new Discovery(child,
                            next.Snapshot is { } snap ? FileSnapshotResult.Success(snap) : null, null, null);
                    continue;
                }

                directoryMemory.Resize(0);
                var directories = new List<ResolvedPath>();
                while (index < entries.Count && EntryAt(index).IsDirectory
                    && directories.Count < MaximumDirectories && EntryAt(index).HasValidName)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var entry = EntryAt(index++);
                    if (_args.MaxDepth is { } limit && depth + 1 >= limit
                        || !Include(entry))
                        continue;
                    if (TryChild(entry.Name, directoryMemory, out var child))
                    {
                        directoryMemory.Grow(DiscoveryEntryMemoryBytes);
                        directories.Add(child);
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
                    directories.Select(directory => directory.Lookup).ToArray(), ListingMetadata, ListingSnapshots,
                    DirectoryAccessPattern.SingleDirectory,
                    cancellationToken).ConfigureAwait(false);
                for (var i = 0; i < directories.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    yield return new Discovery(directories[i], null, listings[i], null);
                }
            }

            bool Include(DirectoryEntry entry) =>
                ShouldIncludeEntry(globs, globDirectory, ignore, path.Display, entry, cancellationToken);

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
