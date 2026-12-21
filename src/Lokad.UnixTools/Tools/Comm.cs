using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Cli;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

[Arguments("Compares two sorted files line by line.", AllowSingleDashLongOptions = false)]
public partial record CommArgs
{
    [Argument("Suppress column 1.", Short = '1', AllowRepeated = true)]
    public bool SuppressFirst { get; init; }

    [Argument("Suppress column 2.", Short = '2', AllowRepeated = true)]
    public bool SuppressSecond { get; init; }

    [Argument("Suppress column 3.", Short = '3', AllowRepeated = true)]
    public bool SuppressCommon { get; init; }

    [Argument("Input files.", Name = "file")]
    public RawShellPath[] Files { get; init; } = [];
}

/// <summary>Produces the three conventional relations between two sorted line streams.</summary>
public sealed class Comm : IShellTool
{
    private static readonly ReadOnlyMemory<byte> HelpMessage = Utf8Text.Encode("""
        Usage: comm [OPTION]... FILE1 FILE2
        Compare two sorted files line by line.

          -1  suppress lines unique to FILE1
          -2  suppress lines unique to FILE2
          -3  suppress lines common to both files
              --help  display this help and exit
        """);

    private readonly IReadOnlyList<TextInputOperand> _operands;
    private readonly FileDescriptor _stdIn;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;
    private readonly CommArgs _args;

    private Comm(
        IReadOnlyList<TextInputOperand> operands,
        FileDescriptor stdIn,
        FileDescriptor stdOut,
        FileDescriptor stdErr,
        CommArgs args)
    {
        _operands = operands;
        _stdIn = stdIn;
        _stdOut = stdOut;
        _stdErr = stdErr;
        _args = args;
    }

    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (invocation.CommandName is not "comm" && !invocation.CommandName.EndsWith("/comm"))
        {
            return null;
        }

        if (invocation.Arguments.Count == 1 && invocation.Arguments[0].Bytes.Span.SequenceEqual("--help"u8))
        {
            return new TextToolHelp(HelpMessage, invocation.StdOut, failureExitCode: 1);
        }

        CommArgs args;
        try
        {
            if (!invocation.TryGetTextArguments(out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            args = Parser.Parse<CommArgs>(textArguments);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"comm: {ex.Message}\n"), invocation, 2);
        }

        if (args.Files.Length != 2)
        {
            return new Error(Utf8Text.Encode("comm: expected exactly two file operands\n"), invocation, 2);
        }

        var operands = TextToolIO.ResolveOperands(args.Files, invocation.CurrentDirectory);
        if (TextToolIO.ReferToSameStandardInput(operands))
        {
            return new Error(Utf8Text.Encode("comm: both files cannot be standard input\n"), invocation, 2);
        }

        return new Comm(operands, invocation.StdIn, invocation.StdOut, invocation.StdErr, args);
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        using var memory = new MemoryCapacity(host.MemoryBudget, 0);
        var retainedRecordBytes = new long[2];
        using var output = new ShellOutputBuffer(host, _stdOut, cancellationToken);
        var inputs = await TextToolIO.OpenInputsAsync(
                host,
                _operands,
                _stdIn,
                _stdOut,
                _stdErr,
                "comm",
                TextInputErrorMode.Report,
                memory.Grow,
                cancellationToken)
            .ConfigureAwait(false);
        if (inputs == null)
        {
            return 1;
        }

        var failed = false;
        TextInputFailure? closeFailure = null;
        int operationExitCode;
        try
        {
            operationExitCode = await ProcessInputsAsync().ConfigureAwait(false);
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
                ShellToolErrors.FormatPathError("comm", closed.Input.DisplayName, closed.Error), output, cancellationToken).ConfigureAwait(false);
            return 1;
        }
        return operationExitCode;

        async Task<int> ProcessInputsAsync()
        {
            var left = await ReadRecordAsync(0).ConfigureAwait(false);
            var right = await ReadRecordAsync(1).ConfigureAwait(false);
            while (output.IsOpen && (left.HasValue || right.HasValue))
            {
                if (!left.HasValue)
                {
                    if (right is not { } rightRecord)
                    {
                        break;
                    }

                    await WriteColumnAsync(rightRecord, CommColumn.Second).ConfigureAwait(false);
                    right = await ReadRecordAsync(1).ConfigureAwait(false);
                }
                else if (!right.HasValue)
                {
                    await WriteColumnAsync(left.Value, CommColumn.First).ConfigureAwait(false);
                    left = await ReadRecordAsync(0).ConfigureAwait(false);
                }
                else
                {
                    var comparison = CompareRecords(left.Value, right.Value);
                    if (comparison < 0)
                    {
                        await WriteColumnAsync(left.Value, CommColumn.First).ConfigureAwait(false);
                        left = await ReadRecordAsync(0).ConfigureAwait(false);
                    }
                    else if (comparison > 0)
                    {
                        await WriteColumnAsync(right.Value, CommColumn.Second).ConfigureAwait(false);
                        right = await ReadRecordAsync(1).ConfigureAwait(false);
                    }
                    else
                    {
                        await WriteColumnAsync(left.Value, CommColumn.Common).ConfigureAwait(false);
                        left = await ReadRecordAsync(0).ConfigureAwait(false);
                        right = await ReadRecordAsync(1).ConfigureAwait(false);
                    }
                }
            }

            await output.FlushAsync().ConfigureAwait(false);
            var readFailed = await TextToolIO.ReportRecordReadFailuresAsync(
                host, inputs, _stdOut, output.Result, _stdErr, "comm", cancellationToken).ConfigureAwait(false);
            return output.Result.IsError || readFailed ? 1 : 0;
        }

        async ValueTask<DelimitedRecord?> ReadRecordAsync(int index)
        {
            // The two current records overlap the new read. Refund older records, but retain
            // both readers' raw buffers and the same backing-capacity estimate used by diff.
            memory.Resize((long)retainedRecordBytes.Length * DelimitedRecordReader.RawReadBufferMemoryBytes
                + retainedRecordBytes[0] + retainedRecordBytes[1]);
            var record = await inputs[index].ReadRecordAsync().ConfigureAwait(false);
            retainedRecordBytes[index] = record is { } value
                ? DelimitedRecordReader.GetRetainedMemoryBytes(value.Content) : 0;
            return record;
        }

        async ValueTask WriteColumnAsync(DelimitedRecord record, CommColumn column)
        {
            if (column == CommColumn.First && _args.SuppressFirst
                || column == CommColumn.Second && _args.SuppressSecond
                || column == CommColumn.Common && _args.SuppressCommon)
            {
                return;
            }

            var leadingTabs = column switch
            {
                CommColumn.First => 0,
                CommColumn.Second => _args.SuppressFirst ? 0 : 1,
                CommColumn.Common => (_args.SuppressFirst ? 0 : 1) + (_args.SuppressSecond ? 0 : 1),
                _ => throw new ArgumentOutOfRangeException(nameof(column))
            };
            await output.WriteRepeatedByteAsync((byte)'\t', leadingTabs).ConfigureAwait(false);
            await output.WriteAsync(record.Content).ConfigureAwait(false);
            await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
        }

        static int CompareRecords(DelimitedRecord left, DelimitedRecord right) =>
            ByteMemoryComparer.Compare(left.Content.Span, right.Content.Span);
    }

    private enum CommColumn
    {
        First,
        Second,
        Common
    }
}
