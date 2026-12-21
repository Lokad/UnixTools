using System;
using System.Linq;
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

[Arguments("Merges corresponding or consecutive lines of files.", AllowSingleDashLongOptions = false)]
public partial record PasteArgs
{
    [Argument("Reuse characters from the delimiter list.", Short = 'd', Long = "delimiters")]
    public string? Delimiters { get; init; }

    [Argument("Paste one file at a time.", Short = 's', Long = "serial", AllowRepeated = true)]
    public bool Serial { get; init; }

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
              --help             display this help and exit
        """);

    private readonly IReadOnlyList<TextInputOperand> _operands;
    private readonly FileDescriptor _stdIn;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;
    private readonly ReadOnlyMemory<byte> _delimiters;
    private readonly bool _serial;

    private Paste(
        IReadOnlyList<TextInputOperand> operands,
        FileDescriptor stdIn,
        FileDescriptor stdOut,
        FileDescriptor stdErr,
        ReadOnlyMemory<byte> delimiters,
        bool serial)
    {
        _operands = operands;
        _stdIn = stdIn;
        _stdOut = stdOut;
        _stdErr = stdErr;
        _delimiters = delimiters;
        _serial = serial;
    }

    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (invocation.CommandName is not "paste" && !invocation.CommandName.EndsWith("/paste"))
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
            if (!invocation.TryGetTextArguments(out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            args = Parser.Parse<PasteArgs>(textArguments);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"paste: {ex.Message}\n"), invocation, 2);
        }

        if (!TextToolIO.TryDecodeDelimiterList(args.Delimiters ?? "\t", out var delimiters))
        {
            return new Error(Utf8Text.Encode(
                "paste: delimiter list ends with an unescaped backslash\n"), invocation, 2);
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
            args.Serial);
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

        // Serial mode releases completed file readers. Repeated '-' operands share
        // one reader, which stays alive so later occurrences observe its EOF/error.
        var retainedReaderCount = (_serial ? Math.Min(fileCount, 1) : fileCount)
            + (usesStandardInput ? 1 : 0);
        var fixedMemoryBytes = FixedWorkspaceBytes + PerInputMemoryBytes * _operands.Count
            + (long)retainedReaderCount * DelimitedRecordReader.RawReadBufferMemoryBytes;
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
            await new ShellDiagnosticWriter(host, _stdErr).WriteAsync(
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
            await new ShellDiagnosticWriter(host, _stdErr).WriteAsync(
                ShellToolErrors.FormatPathError("paste", closed.Input.DisplayName, closed.Error), output, cancellationToken).ConfigureAwait(false);
            return 1;
        }
        return operationExitCode;

        async Task<int> ProcessInputsAsync()
        {
            ResetMemoryBudget();
            var openedInputs = await TextToolIO.OpenInputsAsync(
                    host,
                    _operands,
                    _stdIn,
                    _stdOut,
                    _stdErr,
                    "paste",
                    TextInputErrorMode.Report,
                    ReserveMemory,
                    cancellationToken)
                .ConfigureAwait(false);
            if (openedInputs == null)
                return 1;
            inputs = openedInputs;

            if (_serial)
            {
                for (var inputIndex = 0; output.IsOpen && inputIndex < inputs.Count; inputIndex++)
                {
                    var input = inputs[inputIndex];
                    await WriteSerialInputAsync(input).ConfigureAwait(false);
                    if (input.OwnsDescriptor)
                        input.Dispose();
                }
            }
            else
            {
                await WriteParallelInputsAsync(inputs).ConfigureAwait(false);
            }

            await output.FlushAsync().ConfigureAwait(false);
            var readFailed = await TextToolIO.ReportRecordReadFailuresAsync(
                host, inputs, _stdOut, output.Result, _stdErr, "paste", cancellationToken).ConfigureAwait(false);
            return output.Result.IsError || readFailed ? 1 : 0;
        }

        async Task WriteSerialInputAsync(TextInput input)
        {
            var delimiterIndex = 0;
            var first = true;
            while (output.IsOpen)
            {
                ResetMemoryBudget();
                var record = await input.ReadRecordAsync().ConfigureAwait(false);
                if (!record.HasValue)
                    break;

                if (!first)
                {
                    await WriteDelimiterAsync(delimiterIndex).ConfigureAwait(false);
                    delimiterIndex++;
                }

                await output.WriteAsync(record.Value.Content).ConfigureAwait(false);
                record = null;
                first = false;
            }

            await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
        }

        async Task WriteParallelInputsAsync(IReadOnlyList<TextInput> openedInputs)
        {
            var records = new DelimitedRecord?[openedInputs.Count];
            while (output.IsOpen)
            {
                ResetMemoryBudget();
                var hasRecord = false;
                for (var inputIndex = 0; inputIndex < openedInputs.Count; inputIndex++)
                {
                    records[inputIndex] = await openedInputs[inputIndex].ReadRecordAsync().ConfigureAwait(false);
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

                await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
            }
        }

        void ResetMemoryBudget()
        {
            // Previous records have been released; readers can still own one raw
            // buffer each. Charge new allocations (including split-record growth)
            // only until this row/serial record has been written and released.
            cancellationToken.ThrowIfCancellationRequested();
            memory.Resize(fixedMemoryBytes);
        }

        void ReserveMemory(long bytes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            memory.Grow(bytes);
        }

        async ValueTask WriteDelimiterAsync(int delimiterIndex)
        {
            if (_delimiters.IsEmpty)
                return;

            var delimiter = _delimiters.Span[delimiterIndex % _delimiters.Length];
            if (!TextToolIO.IsEmptyDelimiter(delimiter))
            {
                await output.WriteByteAsync(delimiter).ConfigureAwait(false);
            }
        }
    }

}
