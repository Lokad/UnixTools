using System;
using System.Collections.Generic;
using System.IO;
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
    /// <summary>
    ///     File size below which rg materializes content in background before searching it.
    /// </summary>
    private const long SmallFileSearchThresholdBytes = FileReadAhead<SmallFileLoadResult>.MaximumFileBytes;
    /// <summary>
    ///     Number of lines requested from one large file search step.
    /// </summary>
    private const int LargeSearchBatchSize = 256;

    /// <summary>
    ///     Searches files while overlapping file content retrieval with CPU-bound matching.
    /// </summary>
    /// <remarks>
    ///     Up to four small files load ahead; completed buffers retain their slots until consumed.
    ///     One owner matches and writes in discovery order. Large inputs are streamed, not prefetched.
    ///     Quiet searches first inspect buffered snapshots in the current discovery batch,
    ///     because they have no ordered stdout.
    ///     Quiet success supersedes earlier input failures. Failures on the winning
    ///     input still count. --no-messages suppresses only diagnostics.
    /// </remarks>
    /// <returns>Whether any file matched, any selected input failed, and stdout can accept more output.</returns>
    private async Task<SearchOutcome> SearchFilesAsync(
        IShellHost host,
        ShellDiagnosticWriter diagnostics,
        IReadOnlyList<SearchInput> files,
        PatternSet patternSet,
        SearchBudget budget,
        SearchOutput groups,
        bool hadError,
        CancellationToken cancellationToken)
    {
        await using var pending = new FileReadAhead<SmallFileLoadResult>(
            (file, token) => LoadSmallFileAsync(host, file, token),
            static content =>
            {
                if (content.Close.Exception is { SourceException: MemoryBudgetExceededException } refusal)
                    refusal.Throw();
                return Task.CompletedTask;
            }, budget.Charge, budget.Release, cancellationToken);
        var anyMatch = false;
        var output = DescriptorWriteResult.Open;
        var nextPrefetch = 0;
        // Quiet searches have no ordered stdout. Try already-buffered input before
        // starting downloads.
        if (StopOnFirstFile)
        {
            foreach (var file in files)
            {
                if (file.Snapshot?.IsBuffered != true)
                    continue;
                var search = await SearchFileAsync(file).ConfigureAwait(false);
                if (search.Matched)
                    return search;
                hadError |= search.HadError;
                if (!search.Output.CanAcceptMore)
                    return search with { HadError = hadError };
            }
        }

        for (var index = 0; index < files.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = files[index];
            if (StopOnFirstFile && file.Snapshot?.IsBuffered == true)
                continue;
            // Completed buffers occupy a slot until consumed. Matching/output stay
            // on this owner in discovery order while small downloads overlap.
            while (_args.MaxBytes == null && !_args.Count && !_args.Multiline && pending.Count < FileReadAhead<SmallFileLoadResult>.MaximumFiles
                && nextPrefetch < files.Count)
            {
                var candidateIndex = nextPrefetch++;
                var candidate = files[candidateIndex];
                if (candidateIndex < index || candidate.Snapshot is not { } candidateSnapshot
                    || !FileReadAhead<SmallFileLoadResult>.CanLoad(candidateSnapshot))
                    continue;
                pending.Add(candidateIndex, candidateSnapshot);
            }

            SearchOutcome search;
            if (pending.TryGetValue(index, out var load))
            {
                var content = await load.ConfigureAwait(false);
                using var fileBudget = budget.CreateFileBudget();
                search = await SearchLoadedFileAsync(file, content, fileBudget).ConfigureAwait(false);
                pending.Release(index);
            }
            else
                search = await SearchFileAsync(file).ConfigureAwait(false);
            if (StopOnFirstFile && search.Matched)
                return search;
            anyMatch |= search.Matched;
            hadError |= search.HadError;
            output = search.Output;
            if (!output.CanAcceptMore)
                return new SearchOutcome(anyMatch, hadError, output);
        }
        return new SearchOutcome(anyMatch, hadError, output);

        async Task<SearchOutcome> SearchFileAsync(SearchInput file)
        {
            using var fileBudget = budget.CreateFileBudget();
            // Preserve small-file size checks when an option selects sequential search.
            if (_args.MaxBytes == null && (_args.Count || _args.Multiline) && file.Snapshot is { IsBuffered: false } small
                && small.Size is < SmallFileSearchThresholdBytes)
            {
                fileBudget.Charge(small.Size.Value);
                var content = await LoadSmallFileAsync(host, small, cancellationToken).ConfigureAwait(false);
                return await SearchLoadedFileAsync(file, content, fileBudget).ConfigureAwait(false);
            }
            var opened = file.Snapshot is { } snapshot
                ? await host.OpenReadAsync(snapshot, FileReadOpenMode.Immediate, cancellationToken).ConfigureAwait(false)
                : await host.OpenInputAsync(file.Path.Lookup, file.Resolution, allowFifo: true, cancellationToken).ConfigureAwait(false);
            var descriptor = opened.FileDescriptor;

            if (descriptor is not { } openedDescriptor)
            {
                await ReportFileErrorAsync(
                        diagnostics,
                        ShellToolErrors.FormatPathError("rg", file.Path.Display, opened.Error),
                        cancellationToken)
                    .ConfigureAwait(false);
                return new SearchOutcome(false, true, diagnostics.CanWriteTo(_stdOut)
                    ? DescriptorWriteResult.Open : diagnostics.Result);
            }

            var failed = hadError && !StopOnFirstFile;
            SearchOutcome result;
            OperationError? closeError = null;
            try
            {
                using var input = new EncodingLineReader(_inputEncoding, host, openedDescriptor,
                    ShouldDecompress(file.Path.Absolute.Path), _args.MaxBytes, fileBudget.MemoryBudget);
                var source = file.Snapshot is null ? SearchSource.Fifo : SearchSource.File;
                using var reader = new SearchRecords(input, _args, source, fileBudget.MemoryBudget, cancellationToken);
                result = await SearchReaderAsync(host, diagnostics, input, reader,
                        file.Name, patternSet, fileBudget, groups, SearchAsBinary(file.Path.Absolute), cancellationToken)
                    .ConfigureAwait(false);
                failed |= result.HadError || result.Output.IsError;
            }
            catch
            {
                failed = true;
                throw;
            }
            finally
            {
                closeError = await host.CloseOwnedDescriptorAsync(openedDescriptor, operationFailed: failed).ConfigureAwait(false);
            }
            if (closeError is { } error)
            {
                var written = await ReportReadErrorAsync(diagnostics, file.Path.Display, error, cancellationToken).ConfigureAwait(false);
                return result with { HadError = true, Output = written.CanAcceptMore ? result.Output : written };
            }
            return result;
        }

        async Task<SearchOutcome> SearchLoadedFileAsync(SearchInput file, SmallFileLoadResult content, SearchBudget fileBudget)
        {
            var path = file.Path;
            if (content.OpenError is { } openError)
            {
                await ReportFileErrorAsync(diagnostics, ShellToolErrors.FormatPathError("rg", path.Display, openError), cancellationToken)
                    .ConfigureAwait(false);
                return new SearchOutcome(false, true, diagnostics.CanWriteTo(_stdOut)
                    ? DescriptorWriteResult.Open : diagnostics.Result);
            }
            var observeClose = !hadError || StopOnFirstFile;
            if (observeClose && content.ReadError is null)
                content.Close.Exception?.Throw();
            var inputError = content.ReadError ?? (observeClose ? content.Close.Error : null);
            if (inputError is { } readError)
            {
                var output = await ReportReadErrorAsync(diagnostics, path.Display, readError, cancellationToken).ConfigureAwait(false);
                if (_args.Multiline || _args.ListFilesWithoutMatch || !output.CanAcceptMore)
                    return new SearchOutcome(false, true, output);
            }
            using var input = new EncodingLineReader(_inputEncoding, content.Content,
                ShouldDecompress(path.Absolute.Path), fileBudget.MemoryBudget);
            using var reader = new SearchRecords(input, _args, SearchSource.File, fileBudget.MemoryBudget, cancellationToken);
            var result = await SearchReaderAsync(host, diagnostics, input, reader,
                    file.Name, patternSet, fileBudget, groups, SearchAsBinary(path.Absolute), cancellationToken)
                .ConfigureAwait(false);
            return result with { HadError = result.HadError || inputError.HasValue };
        }

        // Loads a small file through the host; every successful open is closed before returning.
        static async Task<SmallFileLoadResult> LoadSmallFileAsync(
            IShellHost host,
            FileSnapshot file,
            CancellationToken cancellationToken)
        {
            var opened = await host.OpenReadAsync(file, FileReadOpenMode.Immediate, cancellationToken).ConfigureAwait(false);
            if (opened.FileDescriptor is not { } descriptor)
                return new SmallFileLoadResult(ReadOnlyMemory<byte>.Empty, opened.Error, null, default);

            OperationError? readError = null;
            byte[] buffer = [];
            var length = 0;
            DescriptorCloseResult close;
            try
            {
                using var stream = new HostDescriptorReadStream(host, descriptor, cancellationToken);
                // The known size allows one allocation, avoiding the growing buffer and final copy
                // in TryReadAllBytesAsync while retaining its one-byte overflow check.
                buffer = new byte[checked((int)(file.Size ?? throw new InvalidOperationException("Small search requires a known size.")))];
                // Retain the successfully copied prefix if a later read fails.
                while (length < buffer.Length)
                {
                    var read = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken).ConfigureAwait(false);
                    if (read == 0)
                        break;
                    length += read;
                }

                if (length == buffer.Length && await stream.ReadAsync(new byte[1], cancellationToken).ConfigureAwait(false) != 0)
                    throw new SearchLimitException("rg: file content exceeds its declared size\n");
            }
            catch (IOException exception)
            {
                cancellationToken.ThrowIfCancellationRequested();
                readError = OperationError.FromException(exception);
            }
            finally
            {
                // The scheduler decides whether a prior selected input already failed.
                // Retain cleanup's exception until selection, without retaining the descriptor.
                close = await ShellDescriptorCleanup.TryCloseOwnedAsync(host, descriptor).ConfigureAwait(false);
            }
            return new SmallFileLoadResult(buffer.AsMemory(0, length), null, readError, close);
        }
    }

    /// <summary>
    ///     Searches lines supplied by a host descriptor or a completed small-file load.
    /// </summary>
    /// <returns>Whether the descriptor matched and stdout can accept more output.</returns>
    private async Task<SearchOutcome> SearchReaderAsync(
        IShellHost host,
        ShellDiagnosticWriter diagnostics,
        EncodingLineReader input,
        SearchRecords reader,
        InputName path,
        PatternSet patternSet,
        SearchBudget budget,
        SearchOutput groups,
        bool searchAsBinary,
        CancellationToken cancellationToken)
    {
        groups.BeginInput();
        groups.Events?.BeginSearch(path);
        var summary = _args.Count || ListsFilesByMatch || QuietSearch;
        groups.Stats?.BeginSearch(summary ? 0 : budget.BytesPrinted);
        var outcome = _args.Multiline || summary
            ? await SearchCountOrMultilineAsync(host, diagnostics, reader, input, path, patternSet, budget,
                groups, searchAsBinary, cancellationToken).ConfigureAwait(false)
            : await SearchLinesAsync().ConfigureAwait(false);
        groups.Stats?.EndSearch(reader.BytesSearched, summary ? 0 : budget.BytesPrinted);
        if (outcome.Output.CanAcceptMore && groups.Events is { } events)
        {
            var output = await events.EndSearchAsync(reader.BytesSearched, input.NulOffset, outcome.Matched).ConfigureAwait(false);
            return outcome with { Output = output };
        }
        return outcome;

        async Task<SearchOutcome> SearchLinesAsync()
        {
            using var search = new LineSearch(this, host, path, patternSet, budget, groups, searchAsBinary, input);
            while (!search.Completed && !await reader.ReachedEof().ConfigureAwait(false))
            {
                if (SkipBinary(path, input.NulOffset))
                    break;
                await search.ProcessAsync(reader.ReadRecord(), cancellationToken).ConfigureAwait(false);
            }
            if (!SkipBinary(path, input.NulOffset))
                await search.FinishAsync(cancellationToken).ConfigureAwait(false);
            diagnostics.Observe(_stdOut, search.Output);
            if (input.ReadError is { } error)
            {
                var output = await ReportReadErrorAsync(diagnostics, path.Display, error, cancellationToken).ConfigureAwait(false);
                if (!output.CanAcceptMore)
                    return new SearchOutcome(search.HasMatch, true, output);
            }
            return new SearchOutcome(search.HasMatch, input.HadReadError, search.Output);
        }
    }

    /// <summary>
    ///     Couples a resolved file path with the snapshot selected during search preparation.
    /// </summary>
    private readonly record struct SearchInput(ResolvedPath Path, FileSnapshotResult Resolution, InputName Name)
    {
        public FileSnapshot? Snapshot => Resolution.Snapshot;
    }

    private readonly record struct SmallFileLoadResult(
        ReadOnlyMemory<byte> Content, OperationError? OpenError, OperationError? ReadError, DescriptorCloseResult Close);

}
