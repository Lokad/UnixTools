// Executes parsed sed commands over IShellHost descriptors. Input is processed as
// a delimited record stream with bounded blob-backed output batches; selector and regex
// state is reused across cycles, while in-place edits are staged in a temporary VFS
// file and installed only after successful input processing and output finalization.
// In-place output uses WriteFileAsync and requires a writable host.

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting.Exceptions;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

internal static class SedExecutor
{
    // The VFS is blob-backed, so bounded batches avoid per-line blob-writer calls without
    // introducing the whole-file buffering and allocation profile of a regular filesystem.
    private const int OutputBatchBytes = 32 * 1024;
    private static readonly ReadOnlyMemory<byte> Newline = "\n"u8.ToArray();

    private static readonly ReadOnlyMemory<byte> Nul = "\0"u8.ToArray();

    internal static async Task<int> ExecuteAsync(
        IShellHost host,
        SedInvocation invocation,
        IUnixRegexEngine? regexEngine,
        UnixRegexTextMode regexTextMode,
        CancellationToken cancellationToken)
    {
        var diagnostics = new ShellDiagnosticWriter(host, invocation.StdErr);
        try
        {
            return await ExecuteCoreAsync(host, invocation, diagnostics, regexEngine, regexTextMode, cancellationToken).ConfigureAwait(false);
        }
        catch (MemoryBudgetExceededException)
        {
            await diagnostics.WriteAsync("sed: shared memory budget exhausted\n"u8.ToArray(), cancellationToken)
                .ConfigureAwait(false);
            return 2;
        }
        catch (UnixRegexMatchLimitException)
        {
            await diagnostics.WriteAsync(
                    SedMessages.ErrorRegexMatchLimit,
                    cancellationToken)
                .ConfigureAwait(false);
            return 2;
        }
    }

    // Terminal stdout stops further writes and later input work, retaining lookahead and
    // the lazy 32 KiB buffer. Write failure returns 1; ordinary closure keeps prior errors
    // and selected quit statuses. Terminal temporary output instead rejects that edit:
    // originals/backups stay untouched and later files remain eligible. Owned cleanup
    // cannot mask processing failure; temporary removal is best effort, not atomic recovery.
    private static async Task<int> ExecuteCoreAsync(
        IShellHost host,
        SedInvocation invocation,
        ShellDiagnosticWriter diagnostics,
        IUnixRegexEngine? regexEngine,
        UnixRegexTextMode regexTextMode,
        CancellationToken cancellationToken)
    {
        if (invocation.ShowHelp)
        {
            var output = await host.WriteAsync(invocation.StdOut, SedMessages.HelpText, cancellationToken)
                .ConfigureAwait(false);
            if (output.IsError)
            {
                await diagnostics.ReportOutputFailureAsync("sed", invocation.StdOut, output, cancellationToken).ConfigureAwait(false);
                return 1;
            }
            return 0;
        }

        if (!invocation.ErrorMessage.IsEmpty)
        {
            await diagnostics.WriteAsync(invocation.ErrorMessage, cancellationToken).ConfigureAwait(false);
            return 2;
        }

        var hadError = false;
        var commands = new List<SedCommand>();
        using var regexCache = new SedRegexCache(host.MemoryBudget, regexEngine, regexTextMode, cancellationToken);
        var scriptLoad = await AppendScriptCommandsAsync(
                host,
                invocation,
                regexCache,
                commands,
                cancellationToken)
            .ConfigureAwait(false);
        if (!scriptLoad.Error.IsEmpty)
        {
            await diagnostics.WriteAsync(scriptLoad.Error, cancellationToken).ConfigureAwait(false);
            return 2;
        }

        var context = new SedExecutionContext();
        var selectorStates = CreateSelectorStates(scriptLoad.SelectorStateCount);
        using var outputBuffers = new SedOutputBuffers(host.MemoryBudget);
        var joinInputs = !invocation.SeparateInputs && invocation.Paths.Count > 1
            && commands.Exists(static command => command.Kind is SedCommandKind.Next or SedCommandKind.AppendNext
                || command.Selector.Address.Start.Kind == SedAddressTermKind.LastLine
                || command.Selector.Address.End.Kind == SedAddressTermKind.LastLine);

        if (invocation.Paths.Count == 0)
        {
            if (invocation.InPlace)
            {
                await diagnostics.WriteAsync(
                        Utf8Text.Encode("sed: -i requires at least one input file\n"),
                        cancellationToken)
                    .ConfigureAwait(false);
                return 1;
            }

            var processResult = await ProcessDescriptorAsync(
                    host,
                    invocation,
                    commands,
                    CreateInputReader(invocation.StdIn),
                    context,
                    selectorStates,
                    outputBuffers,
                    isLastInput: true,
                    invocation.StdOut,
                    advanceInput: null,
                    hasMoreInputs: static () => false,
                    cancellationToken)
                .ConfigureAwait(false);
            if (processResult.Failed)
            {
                await ReportProcessingErrorAsync(processResult, ReadOnlyMemory<byte>.Empty).ConfigureAwait(false);
                return 1;
            }

            return processResult.ShouldQuit || processResult.OutputStopped ? processResult.ExitCode : 0;
        }

        for (var index = 0; index < invocation.Paths.Count; index++)
        {
            if (!invocation.InPlace && !diagnostics.CanWriteTo(invocation.StdOut))
                break;
            var path = invocation.Paths[index];
            var absolutePath = path.Absolute;
            if (invocation.InPlace
                && await PathResolution.CheckMutationParentAsync(host, path.Lookup, path.Absolute, cancellationToken).ConfigureAwait(false) is { } parentError)
            {
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("sed", path.Display, parentError), cancellationToken)
                    .ConfigureAwait(false);
                hadError = true;
                continue;
            }
            var open = await OpenInputAsync(path).ConfigureAwait(false);
            var descriptor = open.FileDescriptor;

            if (descriptor is not { } openedDescriptor)
            {
                continue;
            }

            if (invocation.SeparateInputs && index > 0)
            {
                context = new SedExecutionContext();
                Array.Clear(selectorStates);
            }
            if (!invocation.InPlace)
            {
                var activeDescriptor = openedDescriptor;
                var activePath = path;
                var ownsActiveDescriptor = !IsStandardInput(path);
                SedProcessResult processResult;
                var failed = false;
                try
                {
                    processResult = await ProcessDescriptorAsync(
                            host,
                            invocation,
                            commands,
                            CreateInputReader(openedDescriptor),
                            context,
                            selectorStates,
                            outputBuffers,
                            isLastInput: invocation.SeparateInputs || joinInputs || index == invocation.Paths.Count - 1,
                            invocation.StdOut,
                            joinInputs ? AdvanceInputAsync : null,
                            () => index + 1 < invocation.Paths.Count,
                            cancellationToken)
                        .ConfigureAwait(false);
                    failed = processResult.Failed;
                }
                catch
                {
                    failed = true;
                    throw;
                }
                finally
                {
                    if (ownsActiveDescriptor)
                        await CloseInputAsync(activeDescriptor, activePath.Display, failed).ConfigureAwait(false);
                }

                if (processResult.Failed)
                {
                    hadError = true;
                    var diagnostic = await ReportProcessingErrorAsync(processResult, activePath.Display).ConfigureAwait(false);
                    if (processResult.WriteFailed
                        || invocation.StdErr == invocation.StdOut && !diagnostic.CanAcceptMore)
                        return 1;
                }

                if (processResult.ShouldQuit || processResult.OutputStopped)
                {
                    return hadError ? 1 : processResult.ExitCode;
                }

                continue;

                async ValueTask<DelimitedRecordReader?> AdvanceInputAsync(DelimitedRecordReader previous)
                {
                    if (previous.ReadFailure.Error is { } readError)
                    {
                        hadError = true;
                        await diagnostics.WriteAsync(ShellToolErrors.FormatReadError("sed", activePath.Display, readError), cancellationToken).ConfigureAwait(false);
                    }
                    if (ownsActiveDescriptor)
                    {
                        ownsActiveDescriptor = false;
                        await CloseInputAsync(activeDescriptor, activePath.Display, previous.ReadFailure.IsError).ConfigureAwait(false);
                    }
                    if (!diagnostics.CanWriteTo(invocation.StdOut))
                        return null;
                    while (++index < invocation.Paths.Count)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        activePath = invocation.Paths[index];
                        var nextOpen = await OpenInputAsync(activePath).ConfigureAwait(false);
                        if (nextOpen.FileDescriptor is not { } nextDescriptor)
                        {
                            continue;
                        }
                        activeDescriptor = nextDescriptor;
                        ownsActiveDescriptor = !IsStandardInput(activePath);
                        return CreateInputReader(nextDescriptor);
                    }
                    return null;
                }
            }

            var backupPath = string.IsNullOrEmpty(invocation.BackupSuffix)
                ? null
                : new ShellPath(absolutePath.Path + invocation.BackupSuffix);
            var temporaryIndex = 0;
            var temporaryPath = new ShellPath(absolutePath.Path + ".sed-tmp");

            var removeTemporary = false;
            var inPlaceFailed = false;
            using var reader = new SedInputReader(CreateInputReader(openedDescriptor), advanceInput: null, static () => false);
            try
            {
                OperationError? writeError = null;
                var content = new ShellChunkReadStream(ReadTemporaryOutputAsync().GetAsyncEnumerator(cancellationToken));
                async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadTemporaryOutputAsync()
                {
                    await foreach (var chunk in ReadOutputAsync(reader, invocation, commands, context,
                        selectorStates, outputBuffers, isLastInput: true, cancellationToken).ConfigureAwait(false))
                        yield return chunk;
                    // Report before output finalization, so cleanup cannot replace the failed read.
                    reader.ReadFailure.ThrowIfError();
                }
                try
                {
                    await using (content)
                    {
                        while (true)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var temporarySuffix = temporaryIndex == 0 ? ".sed-tmp" : $".sed-tmp.{temporaryIndex}";
                            temporaryPath = new ShellPath(absolutePath.Path + temporarySuffix);
                            temporaryIndex++;
                            if (temporaryPath.Equals(backupPath))
                                continue;

                            // Claim the name before processing input. Collisions leave the stream
                            // untouched, so retries share the same reader and sed state.
                            writeError = await host.WriteFileAsync(
                                new FilePathLookup(temporaryPath, FileLinkFollowing.NoFollow), content,
                                FileCreationMode.CreateNew, cancellationToken).ConfigureAwait(false);
                            if (writeError is not { Kind: OperationErrorKind.AlreadyExists })
                                break;
                        }
                    }
                    removeTemporary = writeError == null;
                    inPlaceFailed = writeError != null || reader.ReadFailure.IsError;
                }
                catch (ShellDescriptorReadException) when (reader.ReadFailure.IsError)
                {
                    inPlaceFailed = true;
                    // The reader retains the error and operand for reporting below.
                }
                catch (ShellDescriptorWriteException exception)
                {
                    inPlaceFailed = true;
                    writeError = exception.Error;
                }
                catch (ClosedPipeException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    // A temporary file must be complete before installation; closure has no provider error.
                    inPlaceFailed = true;
                    writeError = new OperationError("write error\n");
                }
                catch
                {
                    inPlaceFailed = true;
                    throw;
                }
                finally
                {
                    // Input access proves that exclusive creation succeeded, even if writing
                    // or cancellation then threw. A failed claim never owns the colliding file.
                    removeTemporary |= content.ReadStarted;
                    reader.Dispose();
                    inPlaceFailed |= await CloseInputAsync(openedDescriptor, path.Display, inPlaceFailed).ConfigureAwait(false);
                }

                if (writeError is { } temporaryError)
                {
                    var temporaryDisplay = ByteMemoryBuilder.CreateUnaccounted(0).Append(path.Display)
                        .Append(Utf8Text.Encode(temporaryPath.Path[absolutePath.Path.Length..])).ToMemory();
                    await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("sed", temporaryDisplay, temporaryError), cancellationToken)
                        .ConfigureAwait(false);
                    hadError = true;
                    continue;
                }

                if (reader.ReadFailure.Error is { } inputError)
                {
                    await diagnostics.WriteAsync(
                        ShellToolErrors.FormatPathError("sed", path.Display, inputError), cancellationToken)
                        .ConfigureAwait(false);
                    hadError = true;
                    continue;
                }

                if (inPlaceFailed)
                    continue;

                if (backupPath != null)
                {
                    var backupError = await host.CopyFileAsync(
                            path.Lookup,
                            new FilePathLookup(backupPath, FileLinkFollowing.Follow),
                            FileOverwriteMode.ReplaceExisting,
                            cancellationToken)
                        .ConfigureAwait(false);
                    if (backupError is { } backupCopyError)
                    {
                        await diagnostics.WriteAsync(
                                ShellToolErrors.FormatTransferError("sed", path.Display,
                                    ByteMemoryBuilder.CreateUnaccounted(0).Append(path.Display)
                                        .Append(Utf8Text.Encode(invocation.BackupSuffix ?? string.Empty)).ToMemory(), backupCopyError),
                                cancellationToken)
                            .ConfigureAwait(false);
                        hadError = true;
                        continue;
                    }
                }

                var replaceError = await host.CopyFileAsync(
                        new FilePathLookup(temporaryPath, FileLinkFollowing.Follow),
                        path.Lookup,
                        FileOverwriteMode.ReplaceExisting,
                        cancellationToken)
                    .ConfigureAwait(false);
                if (replaceError is { } replaceCopyError)
                {
                    await diagnostics.WriteAsync(
                            ShellToolErrors.FormatTransferError("sed",
                                Utf8Text.Encode(temporaryPath.Path), path.Display, replaceCopyError),
                            cancellationToken)
                        .ConfigureAwait(false);
                    hadError = true;
                    continue;
                }
            }
            catch
            {
                inPlaceFailed = true;
                throw;
            }
            finally
            {
                try
                {
                    // Remove staged content even when processing was canceled.
                    if (removeTemporary)
                    {
                        var deleteError = await host.DeleteFileAsync(new FileEntryPath(temporaryPath), CancellationToken.None).ConfigureAwait(false);
                        if (deleteError is { } temporaryDeleteError)
                        {
                            await diagnostics.WriteAsync(
                                    ShellToolErrors.FormatPathError("sed", Utf8Text.Encode(temporaryPath.Path), temporaryDeleteError),
                                    cancellationToken)
                                .ConfigureAwait(false);
                            hadError = true;
                        }
                    }
                }
                catch when (inPlaceFailed)
                {
                    // Best-effort temporary cleanup cannot replace the original failure.
                }
            }

            if (context.ShouldQuit)
            {
                return hadError ? 1 : context.QuitExitCode;
            }
        }

        return hadError ? 1 : 0;

        static SedSelectorState[] CreateSelectorStates(int count) =>
            count == 0 ? [] : new SedSelectorState[count];

        DelimitedRecordReader CreateInputReader(FileDescriptor descriptor) =>
            new(host, descriptor, invocation.Terminator, DelimitedRecordStorage.Reusable, outputBuffers.ReadMemory.Grow,
                keepBorrow: descriptor != invocation.StdOut && descriptor != invocation.StdErr, cancellationToken);

        async ValueTask<FileOpenResult> OpenInputAsync(ResolvedPath input)
        {
            if (!invocation.InPlace && IsStandardInput(input))
                return FileOpenResult.Opened(invocation.StdIn, null);
            var open = await host.OpenFileAsync(input.Lookup, cancellationToken).ConfigureAwait(false);
            if (open.FileDescriptor == null)
            {
                hadError = true;
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("sed", input.Display, open.Error), cancellationToken).ConfigureAwait(false);
            }
            return open;
        }

        async Task<bool> CloseInputAsync(FileDescriptor descriptor, ReadOnlyMemory<byte> display, bool failed)
        {
            // Await terminal cleanup without allowing it to replace an earlier failure.
            var closeResult = await ShellDescriptorCleanup.CloseAsync(host, descriptor, earlierException: null)
                .ConfigureAwait(false);
            if (!failed && !hadError)
            {
                closeResult.Exception?.Throw();
                if (closeResult.Error is { } error)
                {
                    hadError = true;
                    await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("sed", display, error), cancellationToken).ConfigureAwait(false);
                }
            }
            return !closeResult.Closed;
        }

        async ValueTask<DescriptorWriteResult> ReportProcessingErrorAsync(SedProcessResult result, ReadOnlyMemory<byte> display)
        {
            diagnostics.Observe(invocation.StdOut, result.Output);
            if (result.Output.Error is { } writeError)
                return await diagnostics.WriteAsync(ShellToolErrors.FormatReadError("sed", ReadOnlyMemory<byte>.Empty, writeError),
                    cancellationToken).ConfigureAwait(false);
            if (result.Read.Error is { } readError)
                return await diagnostics.WriteAsync(ShellToolErrors.FormatReadError("sed", display, readError),
                    cancellationToken).ConfigureAwait(false);
            return diagnostics.Result;
        }
    }

    private static bool IsStandardInput(ResolvedPath path) => path.Display.Span.SequenceEqual("-"u8);

    private static async Task<SedScriptLoadResult> AppendScriptCommandsAsync(
        IShellHost host,
        SedInvocation invocation,
        SedRegexCache regexCache,
        List<SedCommand> commands,
        CancellationToken cancellationToken)
    {
        var selectorStateCount = 0;
        var budget = new SedScriptBudget();
        for (var index = 0; index < invocation.Scripts.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = invocation.Scripts[index];
            string script;
            if (source.Kind == SedScriptSourceKind.Inline)
            {
                if (!budget.TryReserveScript(source.Script.Length))
                {
                    return new SedScriptLoadResult(SedMessages.ErrorScriptSizeLimit, selectorStateCount);
                }
                // The script grammar uses ASCII. Map each byte one-to-one for the delimiter parser.
                script = Encoding.Latin1.GetString(source.Script.Span);
            }
            else
            {
                var path = source.Path;
                var borrowed = IsStandardInput(path);
                var open = borrowed ? FileOpenResult.Opened(invocation.StdIn, null)
                    : await host.OpenFileAsync(path.Lookup, cancellationToken).ConfigureAwait(false);
                if (open.FileDescriptor is not { } descriptor)
                {
                    var openErrorMessage = ShellToolErrors.FormatPathError("sed", path.Display, open.Error);
                    return new SedScriptLoadResult(openErrorMessage, selectorStateCount);
                }

                OperationError? closeError = null;
                var loaded = false;
                try
                {
                    using var inputMemory = host.MemoryBudget.CreateScope();
                    var read = await host.TryReadAllBytesAsync(
                        descriptor, budget.RemainingScriptBytes, static _ => { }, inputMemory, cancellationToken).ConfigureAwait(false);
                    if (read is BoundedReadResult.Failed failed)
                        return new SedScriptLoadResult(ShellToolErrors.FormatPathError("sed", path.Display, failed.Failure.Error), selectorStateCount);
                    if (read is not BoundedReadResult.Complete complete
                        || !budget.TryReserveScript(complete.Content.Length))
                        return new SedScriptLoadResult(SedMessages.ErrorScriptSizeLimit, selectorStateCount);
                    script = Encoding.Latin1.GetString(complete.Content.Span);
                    loaded = true;
                }
                finally
                {
                    if (!borrowed)
                    {
                        var close = await ShellDescriptorCleanup.TryCloseOwnedAsync(host, descriptor).ConfigureAwait(false);
                        // Cleanup must preserve both returned failures and thrown read/cancellation errors.
                        if (loaded)
                        {
                            close.Exception?.Throw();
                            closeError = close.Error;
                        }
                    }
                }
                if (closeError is { } failure)
                    return new SedScriptLoadResult(ShellToolErrors.FormatPathError("sed", path.Display, failure), selectorStateCount);
            }

            if (!SedScriptParser.TryParseScript(
                    script,
                    invocation.RegexMode,
                    regexCache,
                    budget,
                    commands,
                    ref selectorStateCount,
                    cancellationToken,
                    out var error))
            {
                return new SedScriptLoadResult(error, selectorStateCount);
            }
        }

        var labels = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var index = 0; index < commands.Count; index++)
            if (commands[index].Kind == SedCommandKind.Label)
                labels[commands[index].Label] = index + 1;
        for (var index = 0; index < commands.Count; index++)
        {
            var command = commands[index];
            if (command.Kind is not (SedCommandKind.Branch or SedCommandKind.BranchIfSubstituted or SedCommandKind.BranchIfNotSubstituted))
                continue;
            var target = commands.Count;
            if (command.Label.Length > 0 && !labels.TryGetValue(command.Label, out target))
                return new SedScriptLoadResult(Encoding.Latin1.GetBytes($"sed: undefined label: {command.Label}\n"), selectorStateCount);
            commands[index] = command.WithTarget(target);
        }
        return new SedScriptLoadResult(ReadOnlyMemory<byte>.Empty, selectorStateCount);
    }

    private static async Task<SedProcessResult> ProcessDescriptorAsync(
        IShellHost host,
        SedInvocation invocation,
        List<SedCommand> commands,
        DelimitedRecordReader inputReader,
        SedExecutionContext context,
        SedSelectorState[] selectorStates,
        SedOutputBuffers buffers,
        bool isLastInput,
        FileDescriptor output,
        Func<DelimitedRecordReader, ValueTask<DelimitedRecordReader?>>? advanceInput,
        Func<bool> hasMoreInputs,
        CancellationToken cancellationToken)
    {
        using var reader = new SedInputReader(inputReader, advanceInput, hasMoreInputs);
        await foreach (var content in ReadOutputAsync(reader, invocation, commands,
            context, selectorStates, buffers, isLastInput, cancellationToken).ConfigureAwait(false))
        {
            var outputResult = await host.WriteAsync(output, content, cancellationToken)
                .ConfigureAwait(false);
            if (!outputResult.CanAcceptMore)
                return new SedProcessResult(context.ShouldQuit, outputResult,
                    context.ShouldQuit ? context.QuitExitCode : 0, reader.ReadFailureReported ? default : reader.ReadFailure);
        }

        return new SedProcessResult(context.ShouldQuit, DescriptorWriteResult.Open,
            context.ShouldQuit ? context.QuitExitCode : 0, reader.ReadFailureReported ? default : reader.ReadFailure);
    }

    // Each nonempty batch borrows a processing buffer until the next MoveNextAsync.
    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadOutputAsync(
        SedInputReader reader,
        SedInvocation invocation,
        IReadOnlyList<SedCommand> commands,
        SedExecutionContext context,
        SedSelectorState[] selectorStates,
        SedOutputBuffers buffers,
        bool isLastInput,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        buffers.Reset(resetLineSeparator: invocation.InPlace, resetHold: invocation.SeparateInputs);
        var separator = invocation.Terminator == 0 ? Nul : Newline;
        await foreach (var chunk in ReadChunksAsync().ConfigureAwait(false))
        {
            if (chunk.Kind == SedOutputChunkKind.Flush)
            {
                if (buffers.OutputBatch is { Length: > 0 } pendingBatch)
                {
                    reader.ReleaseBorrow();
                    yield return pendingBatch.ToMemory();
                    pendingBatch.Truncate(0);
                }
                continue;
            }
            // Preserve a missing final terminator, but separate successive prints of that record.
            var prefixSeparator = buffers.NeedsLineSeparator;
            var suffixSeparator = chunk.Kind == SedOutputChunkKind.Record && chunk.HasTerminator;
            for (var part = 0; part < 3; part++)
            {
                var content = part switch
                {
                    0 => prefixSeparator ? separator : ReadOnlyMemory<byte>.Empty,
                    1 => chunk.Content,
                    _ => suffixSeparator ? separator : ReadOnlyMemory<byte>.Empty
                };
                if (buffers.OutputBatch is { Length: > 0 } outputBatch
                    && content.Length > OutputBatchBytes - outputBatch.Length)
                {
                    reader.ReleaseBorrow();
                    yield return outputBatch.ToMemory();
                    outputBatch.Truncate(0);
                }

                // Preserve direct writes of long lines: splitting them into transfer-sized
                // pieces would turn one store write into many separate Azure block uploads.
                if (content.Length >= OutputBatchBytes)
                {
                    reader.ReleaseBorrow();
                    yield return content;
                }
                else if (!content.IsEmpty)
                    buffers.GetOutputBatch().Append(content);
            }
            buffers.NeedsLineSeparator = chunk.Kind switch
            {
                SedOutputChunkKind.Record => !chunk.HasTerminator,
                SedOutputChunkKind.PartialRecord => false,
                _ => !chunk.Content.IsEmpty && chunk.Content.Span[^1] != (byte)'\n' && chunk.Content.Span[^1] != invocation.Terminator
            };
        }

        if (buffers.OutputBatch is { Length: > 0 } finalBatch)
        {
            reader.ReleaseBorrow();
            yield return finalBatch.ToMemory();
            finalBatch.Truncate(0);
        }

        // Flush markers publish buffered output before opening the next input file.
        async IAsyncEnumerable<SedOutputChunk> ReadChunksAsync()
        {
            var commandOutput = buffers.CommandOutput;
            var appendOutput = buffers.AppendOutput;
            var steps = 0;
            var next = await reader.ReadNextAsync(crossFileBoundary: false).ConfigureAwait(false);
            while (true)
            {
                if (next == null)
                {
                    if (!reader.CanAdvance)
                        yield break;
                    yield return SedOutputChunk.Flush;
                    next = await reader.ReadNextAsync(crossFileBoundary: true).ConfigureAwait(false);
                    if (next == null)
                        yield break;
                }
                var inputLine = next.Value;
                cancellationToken.ThrowIfCancellationRequested();
                // Substituted patterns stay alive through all writes from this input line.
                var patternMemory = buffers.PatternMemory;
                patternMemory.Resize(0);
                // Lookahead reuses the reader's storage. Keep one current-line buffer across all files.
                buffers.CurrentLine.Truncate(0);
                buffers.CurrentLine.Append(inputLine.Content);
                var current = new SedPatternSpace(buffers.CurrentLine.ToMemory(), inputLine.HasTerminator);
                buffers.ReadMemory.Resize(DelimitedRecordReader.RawReadBufferMemoryBytes);
                next = await reader.ReadNextAsync(crossFileBoundary: false).ConfigureAwait(false);
                // Failure ends this input, but is not successful EOF for '$' or separator insertion.
                var descriptorCompleted = next == null && !reader.ReadFailure.IsError;
                context.StartLine(invocation.SuppressAutoPrint, isLastInput && descriptorCompleted && !reader.CanAdvance);
                commandOutput.Truncate(0);
                appendOutput.Truncate(0);
                var inputEnded = false;

                for (var index = 0; index < commands.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (++steps == 1024)
                    {
                        steps = 0;
                        await Task.Yield();
                    }
                    var command = commands[index];
                    var addressMatch = MatchCommand(command);
                    if (addressMatch == SedAddressMatch.NeedsLastLine)
                    {
                        yield return SedOutputChunk.Flush;
                        next = await reader.ReadNextAsync(crossFileBoundary: true).ConfigureAwait(false);
                        context.SetLastLine(descriptorCompleted && next == null && !reader.ReadFailure.IsError);
                        addressMatch = MatchCommand(command);
                    }
                    if (addressMatch != SedAddressMatch.Matched)
                    {
                        if (command.Kind == SedCommandKind.Group)
                            index = command.Target - 1;
                        continue;
                    }

                    switch (command.Kind)
                    {
                        case SedCommandKind.Hold:
                        case SedCommandKind.AppendHold:
                        case SedCommandKind.Get:
                        case SedCommandKind.AppendGet:
                        case SedCommandKind.Exchange:
                        case SedCommandKind.Clear:
                            current = buffers.Transfer(command.Kind, current, invocation.Terminator);
                            break;
                        case SedCommandKind.Print:
                            yield return SedOutputChunk.Line(current);
                            break;
                        case SedCommandKind.PrintFirst:
                            var firstPrintEnd = current.Content.Span.IndexOf(invocation.Terminator);
                            yield return SedOutputChunk.Line(firstPrintEnd < 0 ? current
                                : new SedPatternSpace(current.Content[..firstPrintEnd], true));
                            break;
                        case SedCommandKind.Quit:
                        case SedCommandKind.QuitSilent:
                            context.Quit(printCurrentLine: command.Kind == SedCommandKind.Quit, command.ExitCode);
                            // q finishes earlier prints even under -n; Q leaves them unterminated.
                            if (command.Kind == SedCommandKind.Quit)
                                yield return SedOutputChunk.TerminateLine;
                            break;
                        case SedCommandKind.Branch:
                            index = command.Target - 1;
                            break;
                        case SedCommandKind.BranchIfSubstituted:
                        case SedCommandKind.BranchIfNotSubstituted:
                            var substituted = context.Substituted;
                            context.Substituted = false;
                            if (substituted == (command.Kind == SedCommandKind.BranchIfSubstituted))
                                index = command.Target - 1;
                            break;
                        case SedCommandKind.DeleteFirst:
                            var firstEnd = current.Content.Span.IndexOf(invocation.Terminator);
                            if (firstEnd < 0)
                                context.Delete();
                            else
                            {
                                current = new SedPatternSpace(current.Content[(firstEnd + 1)..], current.HasTerminator);
                                index = -1;
                            }
                            break;
                        case SedCommandKind.Next:
                        case SedCommandKind.AppendNext:
                            if (command.Kind == SedCommandKind.Next)
                            {
                                if (context.ShouldPrint)
                                    yield return PrintCurrentPattern();
                            }
                            if (appendOutput.Length > 0)
                            {
                                yield return appendOutput.ToMemory();
                                appendOutput.Truncate(0);
                            }
                            if (next == null && reader.CanAdvance)
                            {
                                yield return SedOutputChunk.Flush;
                                next = await reader.ReadNextAsync(crossFileBoundary: true).ConfigureAwait(false);
                            }
                            if (next is not { } following)
                            {
                                if (command.Kind == SedCommandKind.Next)
                                    context.Delete();
                                inputEnded = true;
                                break;
                            }
                            buffers.CurrentLine.Truncate(0);
                            if (command.Kind == SedCommandKind.AppendNext)
                                buffers.CurrentLine.Append(current.Content).Append(invocation.Terminator);
                            buffers.CurrentLine.Append(following.Content);
                            current = new SedPatternSpace(buffers.CurrentLine.ToMemory(), following.HasTerminator);
                            // Both patterns now live in CurrentLine; reuse scratch credit for the next read.
                            patternMemory.Resize(0);
                            buffers.ReadMemory.Resize(DelimitedRecordReader.RawReadBufferMemoryBytes);
                            next = await reader.ReadNextAsync(crossFileBoundary: false).ConfigureAwait(false);
                            descriptorCompleted = next == null && !reader.ReadFailure.IsError;
                            context.StartLine(invocation.SuppressAutoPrint, isLastInput && descriptorCompleted && !reader.CanAdvance);
                            break;
                        default:
                            current = ApplyCommand(command, current, context, selectorStates,
                                commandOutput, appendOutput, patternMemory, invocation.Terminator, cancellationToken, out var printSubstitution);
                            if (printSubstitution)
                                yield return SedOutputChunk.Line(current);
                            break;
                    }
                    if (commandOutput.Length > 0)
                    {
                        yield return commandOutput.ToMemory();
                        commandOutput.Truncate(0);
                    }
                    if (inputEnded)
                        break;
                    if (context.IsDeleted)
                    {
                        break;
                    }

                    if (context.ShouldQuit)
                    {
                        break;
                    }
                }

                if (!context.IsDeleted && context.ShouldPrint)
                    yield return PrintCurrentPattern();

                if (appendOutput.Length > 0)
                {
                    yield return appendOutput.ToMemory();
                }

                if (context.ShouldQuit || inputEnded)
                {
                    yield break;
                }

                SedOutputChunk PrintCurrentPattern()
                {
                    // GNU q terminates automatic output even for an unterminated record.
                    if (context.ShouldQuit)
                        return SedOutputChunk.Line(new SedPatternSpace(current.Content, true));
                    // Failed reads can leave partial bytes rather than a complete input record.
                    return !current.HasTerminator && !descriptorCompleted
                        ? SedOutputChunk.PartialLine(current.Content)
                        : SedOutputChunk.Line(current);
                }

                SedAddressMatch MatchCommand(SedCommand command)
                {
                    var selector = command.Selector;
                    ref var state = ref selectorStates[selector.StateIndex];
                    var match = MatchesAddress(selector, current.Content, context,
                        lastLineKnown: next != null || !reader.CanAdvance,
                        ref state, cancellationToken);
                    if (!selector.Negated || match == SedAddressMatch.NeedsLastLine)
                        return match;
                    return match == SedAddressMatch.Matched ? SedAddressMatch.NotMatched : SedAddressMatch.Matched;
                }
            }
        }
    }

    private static SedPatternSpace ApplyCommand(
        SedCommand command,
        SedPatternSpace line,
        SedExecutionContext context,
        SedSelectorState[] selectorStates,
        ByteMemoryBuilder commandOutput,
        ByteMemoryBuilder appendOutput,
        MemoryCapacity memoryBudget,
        byte terminator,
        CancellationToken cancellationToken,
        out bool printSubstitution)
    {
        printSubstitution = false;
        SubstitutionResult ApplySubstitution()
        {
            var regex = command.Regex
                ?? throw new InvalidOperationException("A sed substitution must have a compiled expression.");
            var replacement = new SubstitutionOutput(line.Content, command.Replacement, command.Flags, memoryBudget);
            try
            {
                regex.VisitMatches(line.Content, ref replacement, VisitMatch, cancellationToken);
                return replacement.TryFinish(out var output)
                    ? new SubstitutionResult(new SedPatternSpace(output, line.HasTerminator), true)
                    : new SubstitutionResult(line, false);
            }
            finally
            {
                replacement.Dispose();
            }

            static bool VisitMatch(ReadOnlySpan<UnixRegexCapture> captures, ref SubstitutionOutput output) =>
                output.AppendMatch(captures);
        }

        switch (command.Kind)
        {
            case SedCommandKind.Delete:
                context.Delete();
                return line;
            case SedCommandKind.LineNumber:
                Span<byte> digits = stackalloc byte[20];
                var length = NumberFormatting.WritePaddedNumber(context.LineNumber, 0, digits);
                commandOutput.Append(digits[..length]).Append(terminator);
                return line;
            case SedCommandKind.List:
                AppendListedLine();
                return line;
            case SedCommandKind.Substitute:
                var substitution = ApplySubstitution();
                context.Substituted |= substitution.Succeeded;
                printSubstitution = substitution.Succeeded && command.Flags.Print;

                return substitution.Line;
            case SedCommandKind.Insert:
                AppendText();
                return line;
            case SedCommandKind.Append:
                appendOutput.Append(command.Text);
                return line;
            case SedCommandKind.Change:
                var ownSelector = command.Selector;
                if (!ownSelector.Address.HasEnd
                    || ownSelector.Negated
                    || selectorStates[ownSelector.StateIndex].Range != SedRangeState.Active)
                {
                    AppendText();
                }

                context.Delete();
                return line;
            default:
                return line;
        }

        // GNU a queues script text verbatim, but i and c write delimited records.
        void AppendText()
        {
            if (!command.Text.IsEmpty)
                commandOutput.Append(command.Text[..^1]).Append(terminator);
        }

        void AppendListedLine()
        {
            var span = line.Content.Span;

            void AppendListedByte(byte value)
            {
                switch (value)
                {
                    case (byte)'\\':
                        commandOutput.Append((byte)'\\');
                        commandOutput.Append((byte)'\\');
                        return;
                    case (byte)'\a':
                        commandOutput.Append((byte)'\\');
                        commandOutput.Append((byte)'a');
                        return;
                    case (byte)'\b':
                        commandOutput.Append((byte)'\\');
                        commandOutput.Append((byte)'b');
                        return;
                    case (byte)'\t':
                        commandOutput.Append((byte)'\\');
                        commandOutput.Append((byte)'t');
                        return;
                    case (byte)'\n':
                        commandOutput.Append("\\n"u8);
                        return;
                    case (byte)'\r':
                        commandOutput.Append((byte)'\\');
                        commandOutput.Append((byte)'r');
                        return;
                    case (byte)'\f':
                        commandOutput.Append((byte)'\\');
                        commandOutput.Append((byte)'f');
                        return;
                    case (byte)'\v':
                        commandOutput.Append((byte)'\\');
                        commandOutput.Append((byte)'v');
                        return;
                }

                if (value is < 32 or 127)
                {
                    commandOutput.Append((byte)'\\');
                    commandOutput.Append((byte)('0' + (value >> 6)));
                    commandOutput.Append((byte)('0' + ((value >> 3) & 7)));
                    commandOutput.Append((byte)('0' + (value & 7)));
                    return;
                }

                commandOutput.Append(value);
            }

            for (var index = 0; index < span.Length; index++)
            {
                AppendListedByte(span[index]);
            }

            commandOutput.Append((byte)'$');
            commandOutput.Append(terminator);
        }
    }

    private struct SubstitutionOutput(ReadOnlyMemory<byte> subject, ReadOnlyMemory<byte> replacement,
        SubstitutionFlags flags, MemoryCapacity memory)
    {
        private const int MaximumInitialOutputBytes = 4096;
        private ByteMemoryBuilder? _output;
        private int _consumed;
        private int _previousEnd;
        private long _occurrences;

        public bool AppendMatch(ReadOnlySpan<UnixRegexCapture> captures)
        {
            var match = captures[0];
            // Adjacent empty matches do not count, even when skipping to occurrence N.
            if (match.ByteLength == 0 && _occurrences > 0 && match.ByteIndex == _previousEnd)
                return true;
            _previousEnd = match.ByteIndex + match.ByteLength;
            if (++_occurrences < flags.First)
                return true;

            var output = _output ??= new ByteMemoryBuilder(Math.Min(subject.Length, MaximumInitialOutputBytes), memory);
            output.Append(subject.Span[_consumed..match.ByteIndex]);
            var template = replacement.Span;
            while (!template.IsEmpty)
            {
                var marker = template.IndexOf((byte)'$');
                if (marker < 0)
                {
                    output.Append(template);
                    break;
                }

                output.Append(template[..marker]);
                // Replacement normalization emits only escaped dollars and numbered captures.
                var selector = template[marker + 1];
                if (selector == (byte)'$')
                    output.Append((byte)'$');
                else
                {
                    var capture = captures[selector - (byte)'0'];
                    if (capture.Success)
                        output.Append(subject.Span.Slice(capture.ByteIndex, capture.ByteLength));
                }
                template = template[(marker + 2)..];
            }

            _consumed = _previousEnd;
            return flags.Global;
        }

        public bool TryFinish(out ReadOnlyMemory<byte> result)
        {
            result = default;
            if (_output is not { } output)
                return false;
            output.Append(subject.Span[_consumed..]);
            result = output.DetachSnapshot();
            return true;
        }

        public void Dispose() => _output?.Dispose();
    }

    private static SedAddressMatch MatchesAddress(
        SedSelector selector,
        ReadOnlyMemory<byte> line,
        SedExecutionContext context,
        bool lastLineKnown,
        ref SedSelectorState state,
        CancellationToken cancellationToken)
    {
        var address = selector.Address;
        if (!address.HasStart)
        {
            return SedAddressMatch.Matched;
        }

        if (!address.HasEnd)
        {
            return MatchTerm(address.Start, selector.StartRegex);
        }

        ref var range = ref state.Range;
        var startsRange = range != SedRangeState.Active;
        if (startsRange)
        {
            if (address.Start.Kind == SedAddressTermKind.LineNumber)
            {
                // n/N or a branch may skip the start line; a numeric range opens only once.
                if (range == SedRangeState.Closed || context.LineNumber < address.Start.Number)
                    return SedAddressMatch.NotMatched;
            }
            else
            {
                var startMatch = MatchTerm(address.Start, selector.StartRegex);
                if (startMatch != SedAddressMatch.Matched)
                    return startMatch;
            }
        }

        // A regex endpoint is first eligible on the following record. The range
        // 0,/re/ is already open when record one arrives.
        if (startsRange && address.End.Kind == SedAddressTermKind.Regex
            && address.Start is not { Kind: SedAddressTermKind.LineNumber, Number: 0 })
        {
            range = SedRangeState.Active;
            return SedAddressMatch.Matched;
        }

        if (address.End.Kind is SedAddressTermKind.LineNumber or SedAddressTermKind.Relative
            or SedAddressTermKind.NextMultiple)
        {
            if (startsRange)
            {
                var end = address.End;
                var count = end.Kind == SedAddressTermKind.NextMultiple
                    ? end.Step - context.LineNumber % end.Step : end.Number;
                state.EndLine = end.Kind == SedAddressTermKind.LineNumber ? end.Number
                    : context.LineNumber + Math.Min(long.MaxValue - context.LineNumber, count);
            }
            // A skipped numeric endpoint closes the range without selecting later lines.
            range = context.LineNumber >= state.EndLine ? SedRangeState.Closed : SedRangeState.Active;
            var matches = context.LineNumber <= state.EndLine
                || startsRange && (address.Start.Kind != SedAddressTermKind.LineNumber
                    || context.LineNumber == address.Start.Number);
            return matches ? SedAddressMatch.Matched : SedAddressMatch.NotMatched;
        }

        var endMatch = MatchTerm(address.End, selector.EndRegex);
        if (endMatch == SedAddressMatch.NeedsLastLine)
            return endMatch;
        // Commit range state only after any required EOF lookahead has completed.
        range = endMatch == SedAddressMatch.Matched ? SedRangeState.Closed : SedRangeState.Active;
        return SedAddressMatch.Matched;

        SedAddressMatch MatchTerm(SedAddressTerm term, IUnixCompiledRegex? regex)
        {
            if (term.Kind == SedAddressTermKind.LastLine && !lastLineKnown)
                return SedAddressMatch.NeedsLastLine;
            var matches = term.Kind switch
            {
                SedAddressTermKind.LineNumber => context.LineNumber == term.Number,
                SedAddressTermKind.Periodic => context.LineNumber >= term.Number
                    && (context.LineNumber - term.Number) % term.Step == 0,
                SedAddressTermKind.LastLine => context.IsLastLine,
                SedAddressTermKind.Regex => regex is { } compiledRegex
                    && compiledRegex.IsMatch(line.Span, cancellationToken),
                _ => false,
            };
            return matches ? SedAddressMatch.Matched : SedAddressMatch.NotMatched;
        }
    }

    private enum SedOutputChunkKind
    {
        Data,
        Record,
        PartialRecord,
        Flush
    }

    private readonly record struct SedOutputChunk(
        ReadOnlyMemory<byte> Content, SedOutputChunkKind Kind, bool HasTerminator)
    {
        internal static SedOutputChunk Flush => new(ReadOnlyMemory<byte>.Empty, SedOutputChunkKind.Flush, false);

        internal static SedOutputChunk TerminateLine => new(ReadOnlyMemory<byte>.Empty, SedOutputChunkKind.Data, false);

        internal static SedOutputChunk Line(SedPatternSpace pattern) =>
            new(pattern.Content, SedOutputChunkKind.Record, pattern.HasTerminator);

        internal static SedOutputChunk PartialLine(ReadOnlyMemory<byte> content) =>
            new(content, SedOutputChunkKind.PartialRecord, false);

        public static implicit operator SedOutputChunk(ReadOnlyMemory<byte> content) => new(content, SedOutputChunkKind.Data, false);
    }

    private sealed class SedOutputBuffers(IMemoryBudget memoryBudget) : IDisposable
    {
        internal IMemoryBudget MemoryBudget => memoryBudget;
        internal MemoryCapacity ReadMemory { get; } = new(memoryBudget, 0);
        internal MemoryCapacity PatternMemory { get; } = new(memoryBudget, 0);
        internal ByteMemoryBuilder CurrentLine { get; private set; } = new(0, memoryBudget);
        private ByteMemoryBuilder Hold { get; set; } = new(0, memoryBudget);
        private bool HoldTerminated { get; set; } = true;
        internal ByteMemoryBuilder AppendOutput { get; } = new(0, memoryBudget);

        internal ByteMemoryBuilder CommandOutput { get; } = new(0, memoryBudget);

        internal ByteMemoryBuilder? OutputBatch { get; private set; }

        internal bool NeedsLineSeparator { get; set; }

        internal ByteMemoryBuilder GetOutputBatch() =>
            OutputBatch ??= new ByteMemoryBuilder(OutputBatchBytes, memoryBudget);

        // The hold buffer owns its bytes across reads, substitutions and file
        // boundaries. Current can be a slice (D) or a substitution snapshot.
        internal SedPatternSpace Transfer(SedCommandKind kind, SedPatternSpace current, byte separator)
        {
            switch (kind)
            {
                case SedCommandKind.Clear:
                    return new SedPatternSpace(ReadOnlyMemory<byte>.Empty, current.HasTerminator);
                case SedCommandKind.Hold:
                case SedCommandKind.AppendHold:
                    if (kind == SedCommandKind.Hold)
                        Hold.Truncate(0);
                    else
                        Hold.Append(separator);
                    Hold.Append(current.Content);
                    HoldTerminated = current.HasTerminator;
                    return current;
                case SedCommandKind.Get:
                    CurrentLine.Truncate(0);
                    CurrentLine.Append(Hold.ToMemory());
                    return new SedPatternSpace(CurrentLine.ToMemory(), HoldTerminated);
                case SedCommandKind.AppendGet:
                    MaterializeCurrent();
                    CurrentLine.Append(separator).Append(Hold.ToMemory());
                    return new SedPatternSpace(CurrentLine.ToMemory(), HoldTerminated);
                case SedCommandKind.Exchange:
                    MaterializeCurrent();
                    (CurrentLine, Hold) = (Hold, CurrentLine);
                    var terminated = HoldTerminated;
                    HoldTerminated = current.HasTerminator;
                    return new SedPatternSpace(CurrentLine.ToMemory(), terminated);
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind));
            }

            void MaterializeCurrent()
            {
                if (current.Content.Equals(CurrentLine.ToMemory()))
                    return;
                CurrentLine.Truncate(0);
                CurrentLine.Append(current.Content);
            }
        }

        public void Dispose()
        {
            Hold.Dispose();
            ReadMemory.Dispose();
            PatternMemory.Dispose();
            CurrentLine.Dispose();
            AppendOutput.Dispose();
            CommandOutput.Dispose();
            OutputBatch?.Dispose();
        }

        internal void Reset(bool resetLineSeparator, bool resetHold)
        {
            if (resetHold)
            {
                Hold.Truncate(0);
                HoldTerminated = true;
            }
            if (resetLineSeparator)
                NeedsLineSeparator = false;
            ReadMemory.Resize(0);
            CurrentLine.Truncate(0);
            AppendOutput.Truncate(0);
            CommandOutput.Truncate(0);
            OutputBatch?.Truncate(0);
        }
    }

    private readonly struct SedProcessResult(
        bool shouldQuit, DescriptorWriteResult output, int successExitCode, ByteReadResult read)
    {
        internal bool ShouldQuit => shouldQuit;

        internal bool WriteFailed => output.IsError;

        internal bool Failed => read.IsError || WriteFailed;

        internal ByteReadResult Read => read;

        internal DescriptorWriteResult Output => output;

        internal bool OutputStopped => !output.CanAcceptMore;

        internal int ExitCode => Failed ? 1 : successExitCode;
    }

    private readonly record struct SedScriptLoadResult(
        ReadOnlyMemory<byte> Error,
        int SelectorStateCount);

    private enum SedAddressMatch
    {
        NotMatched,
        Matched,
        NeedsLastLine
    }

    private enum SedRangeState
    {
        NotStarted,
        Active,
        Closed
    }

    private struct SedSelectorState
    {
        internal SedRangeState Range;
        internal long EndLine;
    }

    private readonly record struct SedPatternSpace(
        ReadOnlyMemory<byte> Content,
        bool HasTerminator);



    private readonly struct SubstitutionResult(SedPatternSpace line, bool succeeded)
    {
        internal SedPatternSpace Line { get; } = line;

        internal bool Succeeded { get; } = succeeded;
    }
}
