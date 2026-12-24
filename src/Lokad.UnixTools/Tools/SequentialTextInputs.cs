using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

/// <summary>An opened file or borrowed stdin occurrence, with metadata bound to that open.</summary>
internal readonly record struct SequentialTextInput(
    FileDescriptor Descriptor, ReadOnlyMemory<byte> DisplayName, long? ReadSize);

/// <summary>Separates a recoverable input failure from output closure or failure.</summary>
internal readonly record struct TextInputProcessingResult(ByteReadResult Read, DescriptorWriteResult Output);

/// <summary>Retains recoverable input status while allowing a final summary to be written.</summary>
internal readonly record struct TextInputsResult(int ExitCode, bool OutputOpen, OperationErrorKind? FirstOpenFailure);

/// <summary>Processes inputs in order without retaining descriptors for later operands.</summary>
internal static class SequentialTextInputs
{
    private static readonly ReadOnlyMemory<byte> StandardInputName = "-"u8.ToArray();

    public static Task<TextInputsResult> ProcessAsync(
        IShellHost host,
        IReadOnlyList<TextInputOperand> operands,
        FileDescriptor standardInput,
        FileDescriptor standardOutput,
        FileDescriptor standardError,
        string commandName,
        Func<SequentialTextInput, Task<TextInputProcessingResult>> process,
        CancellationToken cancellationToken) =>
        ProcessAsync(host, operands, null, standardInput, standardOutput,
            new ShellDiagnosticWriter(host, standardError), commandName, process, cancellationToken);

    /// <summary>Reuses prepared snapshots indexed by operand. Live FIFOs open only when reached.</summary>
    public static Task<TextInputsResult> ProcessAsync(
        IShellHost host,
        IReadOnlyList<TextInputOperand> operands,
        IReadOnlyList<FileSnapshotResult?>? captures,
        FileDescriptor standardInput,
        FileDescriptor standardOutput,
        ShellDiagnosticWriter diagnostics,
        string commandName,
        Func<SequentialTextInput, Task<TextInputProcessingResult>> process,
        CancellationToken cancellationToken) =>
        ProcessAsync(host, operands, captures, standardInput, standardOutput, diagnostics,
            commandName, process, null, cancellationToken);

    /// <summary>A custom open-failure handler owns the diagnostic and returns whether to visit later inputs.</summary>
    public static async Task<TextInputsResult> ProcessAsync(
        IShellHost host,
        IReadOnlyList<TextInputOperand> operands,
        IReadOnlyList<FileSnapshotResult?>? captures,
        FileDescriptor standardInput,
        FileDescriptor standardOutput,
        ShellDiagnosticWriter diagnostics,
        string commandName,
        Func<SequentialTextInput, Task<TextInputProcessingResult>> process,
        Func<ReadOnlyMemory<byte>, OperationError?, ValueTask<bool>>? onOpenFailure,
        CancellationToken cancellationToken)
    {
        var hadError = false;
        OperationErrorKind? firstOpenFailure = null;
        for (var index = 0; index < Math.Max(1, operands.Count); index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!diagnostics.CanWriteTo(standardOutput))
                return new TextInputsResult(hadError || diagnostics.Result.IsError ? 1 : 0, false, firstOpenFailure);
            var operand = operands.Count == 0 ? TextInputOperand.StandardInput : operands[index];
            var descriptor = standardInput;
            var name = operands.Count == 0 ? ReadOnlyMemory<byte>.Empty : StandardInputName;
            long? size = null;
            if (operand.Path is { } path)
            {
                name = path.Display;
                var opened = await host.OpenInputAsync(path.Lookup, captures?[index], allowFifo: true, cancellationToken)
                    .ConfigureAwait(false);
                if (opened.FileDescriptor is not { } openedDescriptor)
                {
                    firstOpenFailure ??= opened.Error?.Kind ?? OperationErrorKind.Unknown;
                    hadError = true;
                    if (onOpenFailure != null)
                    {
                        if (!await onOpenFailure(name, opened.Error).ConfigureAwait(false))
                            return new TextInputsResult(1, diagnostics.CanWriteTo(standardOutput), firstOpenFailure);
                        continue;
                    }
                    // Unwritable diagnostics do not prevent useful stdout from later operands.
                    await diagnostics.WriteAsync(
                        ShellToolErrors.FormatPathError(commandName, name, opened.Error), cancellationToken).ConfigureAwait(false);
                    continue;
                }
                descriptor = openedDescriptor;
                size = opened.ReadSize;
            }

            var failed = false;
            TextInputProcessingResult result;
            try
            {
                result = await process(new SequentialTextInput(descriptor, name, size)).ConfigureAwait(false);
                failed = result.Read.IsError || result.Output.IsError;
                hadError |= result.Read.IsError;
                diagnostics.Observe(standardOutput, result.Output);
                if (result.Read.Error is { } error)
                {
                    await diagnostics.WriteAsync(
                        ShellToolErrors.FormatReadError(commandName, name, error), cancellationToken).ConfigureAwait(false);
                }
            }
            catch
            {
                failed = true;
                throw;
            }
            finally
            {
                if (!operand.IsStandardInput)
                {
                    var closeError = await host.CloseOwnedDescriptorAsync(descriptor, operationFailed: failed || hadError).ConfigureAwait(false);
                    if (closeError is { } error)
                    {
                        hadError = true;
                        await diagnostics.WriteAsync(ShellToolErrors.FormatPathError(commandName, name, error), cancellationToken).ConfigureAwait(false);
                    }
                }
            }
            if (!result.Output.CanAcceptMore || !diagnostics.CanWriteTo(standardOutput))
                return new TextInputsResult(result.Output.IsError || hadError || diagnostics.Result.IsError ? 1 : 0, false, firstOpenFailure);
        }

        return new TextInputsResult(hadError || diagnostics.Result.IsError ? 1 : 0, diagnostics.CanWriteTo(standardOutput), firstOpenFailure);
    }
}
