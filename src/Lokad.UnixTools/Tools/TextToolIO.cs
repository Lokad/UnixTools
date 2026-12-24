using System.Runtime.ExceptionServices;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

/// <summary>Resolves and opens text operands, then coordinates read and close failures.</summary>
internal static partial class TextToolIO
{
    public static IReadOnlyList<TextInputOperand> ResolveOperands(
        IReadOnlyList<RawShellPath> paths,
        ShellPath currentDirectory)
    {
        var operands = new List<TextInputOperand>(paths.Count);
        for (var index = 0; index < paths.Count; index++)
        {
            var raw = paths[index].Raw;
            operands.Add(raw == "-"
                ? TextInputOperand.StandardInput
                : new TextInputOperand(PathResolution.ResolveReadArgument(raw, currentDirectory)));
        }

        return operands;
    }

    internal static ReadOnlyMemory<byte> FormatInputError(
        ReadOnlySpan<byte> prefix, ReadOnlyMemory<byte> name, ReadOnlySpan<byte> suffix, string message)
    {
        // Prefer double quotes only when an apostrophe needs no other shell escaping.
        var quoteStyle = name.Span.Contains((byte)'\'') && name.Span.IndexOfAny("\"$`\\"u8) < 0
            ? ShellQuoteStyle.DoubleQuoted : ShellQuoteStyle.SingleQuoted;
        var diagnostic = BoundedByteMemoryBuilder.CreateUnaccounted(128, ByteMemoryBuilder.MaxMemoryBuilderBytes - 1);
        if (!diagnostic.TryAppend(prefix)
            || !ShellArgumentEscaping.TryAppendQuoted(diagnostic, name.Span, quoteStyle)
            || !diagnostic.TryAppend(suffix)
            || !diagnostic.TryAppend(Utf8Text.Encode(message).Span))
            throw new NotSupportedException("Input diagnostic is too large.");
        return diagnostic.ToMemory();
    }

    // On Linux these commands open their named destination after opening the inputs
    // but before reading them. A directory is an open success followed by a read error.
    internal static async Task<OperationError?> OpenEmptyOutputAsync(
        IShellHost host, ResolvedPath destination, FileCreationMode creation, CancellationToken token)
    {
        var opened = await host.OpenWritableFileAsync(destination.Lookup, WritableFileOpenMode.WriteTruncate,
            creation, FileWriteRetention.AllowInMemory, token).ConfigureAwait(false);
        if (opened.FileDescriptor is not { } descriptor)
            return opened.Error ?? new OperationError("Cannot open file\n");
        return await host.CloseOwnedDescriptorAsync(descriptor, operationFailed: false).ConfigureAwait(false);
    }

    public static bool ReferToSameStandardInput(IReadOnlyList<TextInputOperand> operands) =>
        operands.Count == 2 && operands[0].IsStandardInput && operands[1].IsStandardInput;

    public static Task<IReadOnlyList<TextInput>?> OpenInputsAsync(
        IShellHost host,
        IReadOnlyList<TextInputOperand> operands,
        FileDescriptor standardInput,
        FileDescriptor standardOutput,
        FileDescriptor standardError,
        string toolName,
        TextInputErrorMode errorMode,
        Action<long> reserveRecordMemory,
        CancellationToken cancellationToken) =>
        OpenInputsAsync(host, operands, standardInput, standardOutput, standardError, toolName,
            errorMode, reserveRecordMemory, (byte)'\n', cancellationToken);

    public static async Task<IReadOnlyList<TextInput>?> OpenInputsAsync(
        IShellHost host,
        IReadOnlyList<TextInputOperand> operands,
        FileDescriptor standardInput,
        FileDescriptor standardOutput,
        FileDescriptor standardError,
        string toolName,
        TextInputErrorMode errorMode,
        Action<long> reserveRecordMemory,
        byte terminator,
        CancellationToken cancellationToken)
    {
        var inputs = new List<TextInput>(operands.Count);
        TextInput? openedStandardInput = null;
        TextInput? absent = null;
        try
        {
            for (var index = 0; index < operands.Count; index++)
            {
                var operand = operands[index];
                if (operand.Path is not { } path)
                {
                    openedStandardInput ??= new TextInput(
                        standardInput,
                        Utf8Text.Encode("-"),
                        ownsDescriptor: false,
                        host,
                        reserveRecordMemory,
                        terminator,
                        keepBorrow: standardInput != standardOutput && standardInput != standardError,
                        cancellationToken);
                    inputs.Add(openedStandardInput);
                    continue;
                }

                FileSnapshotResult? captured = null;
                var allowFifo = true;
                DateTimeOffset? modifiedAt = null;
                if (operand.Resolution is { } result)
                {
                    // Only a lookup can establish absence. Reuse its capture so a later
                    // open or read failure cannot turn into a successful empty comparison.
                    if ((errorMode & TextInputErrorMode.EmptyMissing) != 0 &&
                        (result.Error?.Kind == OperationErrorKind.NotFound ||
                         result.Error == null && result.Info.Kind == FilePathKind.Missing))
                    {
                        if (absent != null)
                        {
                            var missing = new OperationError("No such file or directory\n") { Kind = OperationErrorKind.NotFound };
                            await ShellToolErrors.WritePathErrorAsync(host, standardError, toolName,
                                absent.DisplayName, missing, cancellationToken).ConfigureAwait(false);
                            await ReportFailureAsync(path, missing).ConfigureAwait(false);
                            return null;
                        }
                        absent = new TextInput(FileDescriptor.ForDevNull(FileOpenMode.Read), path.Display,
                            ownsDescriptor: false, host, reserveRecordMemory, terminator, keepBorrow: true, cancellationToken)
                            { ReadSize = 0, IsAbsent = true, ModifiedAt = DateTimeOffset.UnixEpoch };
                        inputs.Add(absent);
                        continue;
                    }
                    if (result.Error is { } failure)
                    {
                        await ReportFailureAsync(path, failure).ConfigureAwait(false);
                        return null;
                    }
                    if (result.Info.HasMetadata)
                        modifiedAt = result.Info.Metadata.ModifiedAt;
                    captured = result.File;
                    allowFifo = result.Info.Kind == FilePathKind.Fifo;
                }
                var openedFile = await host.OpenInputAsync(path.Lookup, captured, allowFifo, cancellationToken)
                    .ConfigureAwait(false);
                if (openedFile.FileDescriptor is not { } openedDescriptor)
                {
                    if ((errorMode & TextInputErrorMode.DeferDirectory) != 0 &&
                        openedFile.Error is { Kind: OperationErrorKind.IsDirectory } directory)
                    {
                        inputs.Add(new TextInput(FileDescriptor.ForDevNull(FileOpenMode.Read), path.Display,
                            ownsDescriptor: false, host, reserveRecordMemory, terminator, keepBorrow: true, cancellationToken)
                            { InitialReadError = directory });
                        continue;
                    }
                    await ReportFailureAsync(path, openedFile.Error).ConfigureAwait(false);
                    return null;
                }

                inputs.Add(new TextInput(
                    openedDescriptor,
                    path.Display,
                    ownsDescriptor: true,
                    host,
                    reserveRecordMemory,
                    terminator,
                    keepBorrow: openedDescriptor != standardOutput && openedDescriptor != standardError,
                    cancellationToken) { ReadSize = openedFile.ReadSize, ModifiedAt = modifiedAt });
            }

            return inputs;
        }
        catch
        {
            await CloseInputsAsync(host, inputs, operationFailed: true).ConfigureAwait(false);
            throw;
        }

        async Task ReportFailureAsync(ResolvedPath path, OperationError? error)
        {
            await CloseInputsAsync(host, inputs, operationFailed: true).ConfigureAwait(false);
            inputs.Clear();
            if ((errorMode & TextInputErrorMode.Suppress) == 0)
                await ShellToolErrors.WritePathErrorAsync(host, standardError, toolName, path.Display, error, cancellationToken)
                    .ConfigureAwait(false);
        }
    }

    // A close error must not mask an exception or an earlier read or write failure.
    public static Task<TextInputFailure?> CloseInputsAsync(
        IShellHost host,
        IReadOnlyList<TextInput> inputs,
        ShellOutputBuffer output,
        bool completed) =>
        CloseInputsAsync(host, inputs, operationFailed: !completed || output.Result.IsError || HasReadFailure(inputs));

    public static async Task<TextInputFailure?> CloseInputsAsync(
        IShellHost host,
        IReadOnlyList<TextInput> inputs,
        bool operationFailed)
    {
        ExceptionDispatchInfo? failure = null;
        TextInputFailure? error = null;
        for (var index = 0; index < inputs.Count; index++)
        {
            var input = inputs[index];
            try { input.Dispose(); }
            catch (Exception exception) { failure ??= ExceptionDispatchInfo.Capture(exception); }
            if (!input.OwnsDescriptor)
            {
                continue;
            }

            var close = await ShellDescriptorCleanup.CloseAsync(host, input.Descriptor, failure).ConfigureAwait(false);
            if (error == null && failure == null && close.Error is { } closeError)
                error = new TextInputFailure(input, closeError);
            failure = close.Exception;
        }
        if (operationFailed)
            return null;
        if (error != null)
            return error;
        failure?.Throw();
        return null;
    }

    public static async Task ReadRemainingRecordsAsync(
        TextInput leftInput,
        TextInput rightInput,
        DelimitedRecord? left,
        DelimitedRecord? right,
        List<DelimitedRecord> leftRecords,
        List<DelimitedRecord> rightRecords,
        TextDiffMemoryBudget budget)
    {
        while (left.HasValue || right.HasValue)
        {
            if (left is { } leftRecord)
            {
                budget.ReserveRecords(1);
                leftRecords.Add(leftRecord);
            }
            if (right is { } rightRecord)
            {
                budget.ReserveRecords(1);
                rightRecords.Add(rightRecord);
            }

            left = left.HasValue
                ? await leftInput.ReadRecordAsync().ConfigureAwait(false)
                : null;
            right = right.HasValue
                ? await rightInput.ReadRecordAsync().ConfigureAwait(false)
                : null;
        }
    }

    public static bool HasReadFailure(IReadOnlyList<TextInput> inputs)
    {
        for (var index = 0; index < inputs.Count; index++)
        {
            if (inputs[index].RecordReadFailure.IsError)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Reports observed record-read failures once per input and returns whether any occurred.
    /// Does not read more data; stops diagnostics when standard error closes or fails.
    /// </summary>
    public static async ValueTask<bool> ReportRecordReadFailuresAsync(
        IShellHost host,
        IReadOnlyList<TextInput> inputs,
        FileDescriptor standardError,
        string commandName,
        CancellationToken cancellationToken)
    {
        HashSet<TextInput>? reportedInputs = null;
        for (var index = 0; index < inputs.Count; index++)
        {
            var input = inputs[index];
            if (input.RecordReadFailure.Error is not { } error)
                continue;
            reportedInputs ??= [];
            if (!reportedInputs.Add(input))
                continue;

            var output = await host.WriteAsync(standardError,
                    ShellToolErrors.FormatPathError(commandName, input.DisplayName, error), cancellationToken)
                .ConfigureAwait(false);
            if (!output.CanAcceptMore)
                return true;
        }
        return reportedInputs is not null;
    }

    /// <summary>Retains read failures without writing diagnostics to a stopped merged output.</summary>
    public static ValueTask<bool> ReportRecordReadFailuresAsync(
        IShellHost host,
        IReadOnlyList<TextInput> inputs,
        FileDescriptor standardOutput,
        DescriptorWriteResult output,
        FileDescriptor standardError,
        string commandName,
        CancellationToken cancellationToken) =>
        standardError == standardOutput && !output.CanAcceptMore
            ? ValueTask.FromResult(HasReadFailure(inputs))
            : ReportRecordReadFailuresAsync(host, inputs, standardError, commandName, cancellationToken);
}
