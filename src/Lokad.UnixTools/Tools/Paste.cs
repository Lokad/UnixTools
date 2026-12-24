using System;
using Lokad.UnixTools.Hosting.Files;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.Cli;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

[Arguments("Merges corresponding or consecutive lines of files.", ShortOptionSyntax = ShortOptionSyntax.AttachedValues,
    AllowSingleDashLongOptions = false)]
public partial record PasteArgs
{
    [Argument("Reuse characters from the delimiter list.", Short = 'd', Long = "delimiters", ConsumeNextValueVerbatim = true)]
    public string? Delimiters { get; init; }

    [Argument("Paste one file at a time.", Short = 's', Long = "serial", AllowRepeated = true)]
    public bool Serial { get; init; }

    [Argument("Use NUL instead of LF to delimit records.", Short = 'z', Long = "zero-terminated", AllowRepeated = true)]
    public bool ZeroTerminated { get; init; }

    [Argument("Input files.", Name = "file")]
    public RawShellPath[] Files { get; init; } = [];
}

/// <summary>Merges VFS-backed line streams horizontally or serially.</summary>
public sealed class Paste : IShellTool
{
    // Includes input/reader objects, list slots and the parallel row's record slots.
    private const long PerInputMemoryBytes = 512;
    // Output buffer, collection headers and fixed execution state.
    private const long FixedWorkspaceBytes = 128 * 1024;

    private static readonly ReadOnlyMemory<byte> HelpMessage = Utf8Text.Encode("""
        Usage: paste [OPTION]... [FILE]...
        Merge corresponding or consecutive lines of files.

          -d, --delimiters=LIST  reuse characters from LIST instead of tabs
          -s, --serial           paste one file at a time
          -z, --zero-terminated  end records with NUL instead of newline
              --help             display this help and exit
        """);

    private readonly IReadOnlyList<TextInputOperand> _operands;
    private readonly FileDescriptor _stdIn;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;
    private readonly ReadOnlyMemory<byte> _delimiters;
    private readonly bool _serial;
    private readonly byte _terminator;

    private Paste(
        IReadOnlyList<TextInputOperand> operands,
        FileDescriptor stdIn,
        FileDescriptor stdOut,
        FileDescriptor stdErr,
        ReadOnlyMemory<byte> delimiters,
        bool serial,
        byte terminator)
    {
        _operands = operands;
        _stdIn = stdIn;
        _stdOut = stdOut;
        _stdErr = stdErr;
        _delimiters = delimiters;
        _serial = serial;
        _terminator = terminator;
    }

    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (invocation.CommandName is not "paste" && !invocation.CommandName.EndsWith("/paste", StringComparison.Ordinal))
        {
            return null;
        }

        if (invocation.Arguments.Count == 1 && invocation.Arguments[0].Bytes.Span.SequenceEqual("--help"u8))
        {
            return new TextToolHelp(HelpMessage, invocation.StdOut, failureExitCode: 1);
        }

        PasteArgs args;
        try
        {
            if (!TextToolIO.TryGetUnixArguments(invocation,
                [('d', "delimiters")],
                out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 1);
            args = Parser.Parse<PasteArgs>(textArguments);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"paste: {ex.Message}\n"), invocation, 1);
        }

        if (!TextToolIO.TryDecodeDelimiterList(args.Delimiters ?? "\t", out var delimiters))
        {
            return new Error(Utf8Text.Encode(
                "paste: delimiter list ends with an unescaped backslash\n"), invocation, 1);
        }

        var operands = args.Files.Length == 0
            ? [TextInputOperand.StandardInput]
            : TextToolIO.ResolveOperands(args.Files, invocation.CurrentDirectory);
        return new Paste(
            operands,
            invocation.StdIn,
            invocation.StdOut,
            invocation.StdErr,
            delimiters,
            args.Serial,
            args.ZeroTerminated ? (byte)0 : (byte)'\n');
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        var fileCount = 0;
        var usesStandardInput = false;
        foreach (var operand in _operands)
        {
            if (operand.IsStandardInput)
                usesStandardInput = true;
            else
                fileCount++;
        }

        var retainedReaderCount = _serial ? 1 : fileCount + (usesStandardInput ? 1 : 0);
        var fixedMemoryBytes = FixedWorkspaceBytes + PerInputMemoryBytes * (_serial ? 1 : _operands.Count)
            + (long)retainedReaderCount * DelimitedRecordReader.RawReadBufferMemoryBytes;
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        var consumedStdin = false;
        using var memory = new MemoryCapacity(host.MemoryBudget, 0);
        IReadOnlyList<TextInput> inputs = [];
        using var output = new ShellOutputBuffer(host, _stdOut, cancellationToken);
        var failed = false;
        TextInputFailure? closeFailure = null;
        int operationExitCode;
        try
        {
            operationExitCode = await ProcessInputsAsync().ConfigureAwait(false);
        }
        catch (MemoryBudgetExceededException exception)
        {
            failed = true;
            await output.FlushAsync().ConfigureAwait(false);
            await diagnostics.WriteAsync(
                Utf8Text.Encode(exception.Message), output, cancellationToken)
                .ConfigureAwait(false);
            return 1;
        }
        catch
        {
            failed = true;
            throw;
        }
        finally
        {
            closeFailure = await TextToolIO.CloseInputsAsync(host, inputs,
                operationFailed: failed || output.Result.IsError || TextToolIO.HasReadFailure(inputs)).ConfigureAwait(false);
        }
        if (closeFailure is { } closed)
        {
            await diagnostics.WriteAsync(
                ShellToolErrors.FormatPathError("paste", closed.Input.DisplayName, closed.Error), output, cancellationToken).ConfigureAwait(false);
            return 1;
        }
        return operationExitCode;

        async Task<int> ProcessInputsAsync()
        {
            ResetMemoryBudget();
            if (_serial)
            {
                var result = await SequentialTextInputs.ProcessAsync(host, _operands, null,
                    _stdIn, _stdOut, diagnostics, "paste", WriteSerialInputAsync, SerialOpenFailedAsync, cancellationToken).ConfigureAwait(false);
                return result.ExitCode;
            }
            var openedInputs = await TextToolIO.OpenInputsAsync(
                    host,
                    _operands,
                    _stdIn,
                    _stdOut,
                    _stdErr,
                    "paste",
                    TextInputErrorMode.DeferDirectory,
                    ReserveMemory,
                    _terminator,
                    cancellationToken)
                .ConfigureAwait(false);
            if (openedInputs == null)
                return 1;
            inputs = openedInputs;

            await WriteParallelInputsAsync(inputs).ConfigureAwait(false);
            await output.FlushAsync().ConfigureAwait(false);
            var readFailed = await TextToolIO.ReportRecordReadFailuresAsync(
                host, inputs, _stdOut, output.Result, _stdErr, "paste", cancellationToken).ConfigureAwait(false);
            return output.Result.IsError || readFailed ? 1 : 0;
        }

        async ValueTask<bool> SerialOpenFailedAsync(ReadOnlyMemory<byte> name, OperationError? error)
        {
            if (error?.Kind == OperationErrorKind.IsDirectory)
            {
                await output.WriteByteAsync(_terminator).ConfigureAwait(false);
                await output.FlushAsync().ConfigureAwait(false);
            }
            await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("paste", name, error), output, cancellationToken)
                .ConfigureAwait(false);
            return output.IsOpen;
        }

        async Task<TextInputProcessingResult> WriteSerialInputAsync(SequentialTextInput input)
        {
            var stdin = input.DisplayName.Span.SequenceEqual("-"u8);
            var first = true;
            var delimiterIndex = 0;
            var read = ByteReadResult.EndOfFile;
            if (!stdin || !consumedStdin)
            {
                consumedStdin |= stdin;
                using var reader = new DelimitedRecordReader(host, input.Descriptor, _terminator,
                    DelimitedRecordStorage.Reusable, ReserveMemory,
                    keepBorrow: input.Descriptor != _stdOut && input.Descriptor != _stdErr, cancellationToken);
                while (output.IsOpen)
                {
                    ResetMemoryBudget();
                    if (await reader.ReadNextAsync().ConfigureAwait(false) is not { } record)
                        break;
                    if (!first)
                    {
                        await WriteDelimiterAsync(delimiterIndex).ConfigureAwait(false);
                        if (++delimiterIndex >= _delimiters.Length)
                            delimiterIndex = 0;
                    }
                    await output.WriteAsync(record.Content).ConfigureAwait(false);
                    first = false;
                }
                read = reader.ReadFailure;
            }

            // Publish the completed row before any diagnostic or potentially blocking FIFO open.
            await output.WriteByteAsync(_terminator).ConfigureAwait(false);
            await output.FlushAsync().ConfigureAwait(false);
            return new TextInputProcessingResult(read, output.Result);
        }

        async Task WriteParallelInputsAsync(IReadOnlyList<TextInput> openedInputs)
        {
            // Files have independent readers and can reuse a row buffer. Repeated
            // stdin operands share a reader and must preserve earlier columns.
            var readers = new DelimitedRecordReader[openedInputs.Count];
            for (var index = 0; index < readers.Length; index++)
                readers[index] = openedInputs[index].GetRecordReader(openedInputs[index].OwnsDescriptor
                    ? DelimitedRecordStorage.Reusable : DelimitedRecordStorage.Retained);
            var records = new DelimitedRecord?[readers.Length];
            while (output.IsOpen)
            {
                ResetMemoryBudget();
                var hasRecord = false;
                for (var inputIndex = 0; inputIndex < readers.Length; inputIndex++)
                {
                    var reader = readers[inputIndex];
                    records[inputIndex] = reader.TryReadBufferedRecord(out var next)
                        ? next : await reader.ReadNextAsync().ConfigureAwait(false);
                    hasRecord |= records[inputIndex].HasValue;
                }

                if (!hasRecord)
                {
                    return;
                }

                for (var inputIndex = 0; inputIndex < records.Length; inputIndex++)
                {
                    if (inputIndex > 0)
                    {
                        await WriteDelimiterAsync(inputIndex - 1).ConfigureAwait(false);
                    }

                    await output.WriteAsync(records[inputIndex].GetValueOrDefault().Content).ConfigureAwait(false);
                    records[inputIndex] = null;
                }

                await output.WriteByteAsync(_terminator).ConfigureAwait(false);
            }
        }

        void ResetMemoryBudget()
        {
            // Previous records have been released; readers can still own one raw
            // buffer each. Charge new allocations (including split-record growth)
            // only until this row/serial record has been written and released.
            cancellationToken.ThrowIfCancellationRequested();
            if (memory.Bytes != fixedMemoryBytes)
                memory.Resize(fixedMemoryBytes);
        }

        void ReserveMemory(long bytes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            memory.Grow(bytes);
        }

        ValueTask WriteDelimiterAsync(int delimiterIndex)
        {
            if (_delimiters.IsEmpty)
                return ValueTask.CompletedTask;

            var delimiter = _delimiters.Span[delimiterIndex % _delimiters.Length];
            return TextToolIO.IsEmptyDelimiter(delimiter)
                ? ValueTask.CompletedTask : output.WriteByteAsync(delimiter);
        }
    }

}
