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

    [Argument("Use NUL instead of LF to delimit records.", Short = 'z', Long = "zero-terminated", AllowRepeated = true)]
    public bool ZeroTerminated { get; init; }

    [Argument("Print counts for all three columns.", Long = "total", AllowRepeated = true)]
    public bool Total { get; init; }

    [Argument("Separate columns with this string.", Long = "output-delimiter", ConsumeNextValueVerbatim = true)]
    public string[] OutputDelimiters { get; init; } = [];

    [Argument("Stop on the first out-of-order record.", Long = "check-order", AllowRepeated = true)]
    public bool CheckOrder { get; init; }

    [Argument("Skip input order checks.", Long = "nocheck-order", AllowRepeated = true)]
    public bool NoCheckOrder { get; init; }

    [Argument("Input files.", Name = "file")]
    public RawShellPath[] Files { get; init; } = [];
}

/// <summary>Produces the three conventional relations between two sorted line streams.</summary>
public sealed class Comm : IShellTool
{
    private static readonly string[] LongNames = TextToolIO.GnuOptionNames<CommArgs>();

    private static readonly ReadOnlyMemory<byte> HelpMessage = Utf8Text.Encode("""
        Usage: comm [OPTION]... FILE1 FILE2
        Compare two sorted files line by line.

          -1  suppress lines unique to FILE1
          -2  suppress lines unique to FILE2
          -3  suppress lines common to both files
          -z, --zero-terminated  end records with NUL instead of newline
              --total  print a final row of counts for all columns
              --output-delimiter=STR  use STR between columns
              --check-order  stop at the first unsorted record
              --nocheck-order  skip input order checks
              --help  display this help and exit
        """);

    private readonly IReadOnlyList<TextInputOperand> _operands;
    private readonly FileDescriptor _stdIn;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;
    private readonly CommArgs _args;
    private readonly OrderCheck _order;
    private readonly ReadOnlyMemory<byte> _delimiter;
    private readonly byte _terminator;

    private Comm(
        IReadOnlyList<TextInputOperand> operands,
        FileDescriptor stdIn,
        FileDescriptor stdOut,
        FileDescriptor stdErr,
        CommArgs args,
        OrderCheck order,
        ReadOnlyMemory<byte> delimiter)
    {
        _operands = operands;
        _stdIn = stdIn;
        _stdOut = stdOut;
        _stdErr = stdErr;
        _args = args;
        _order = order;
        _delimiter = delimiter;
        _terminator = args.ZeroTerminated ? (byte)0 : (byte)'\n';
    }

    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (invocation.CommandName is not "comm" && !invocation.CommandName.EndsWith("/comm", StringComparison.Ordinal))
        {
            return null;
        }

        if (invocation.Arguments.Count == 1 && invocation.Arguments[0].Bytes.Span.SequenceEqual("--help"u8))
        {
            return new TextToolHelp(HelpMessage, invocation.StdOut, failureExitCode: 1);
        }

        CommArgs args;
        var order = OrderCheck.Automatic;
        try
        {
            if (!TextToolIO.TryGetGnuArguments(invocation, LongNames, [(null, "output-delimiter")],
                out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 1);
            var tokens = TextToolIO.TokenizeArguments<CommArgs>(textArguments);
            var arguments = new List<ITokenizedArguments>(textArguments.Count);
            while (tokens.Shift() is { } token)
            {
                order = MergeOrder.Select(order, token);
                arguments.Add(token);
            }
            args = Parser.ParseTokenized<CommArgs>(new TokenizedArguments(arguments));
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"comm: {ex.Message}\n"), invocation, 1);
        }

        if (args.Files.Length != 2)
        {
            return new Error(Utf8Text.Encode("comm: expected exactly two file operands\n"), invocation, 1);
        }

        var delimiter = args.OutputDelimiters.FirstOrDefault() ?? "\t";
        if (args.OutputDelimiters.Any(value => value != delimiter))
            return new Error("comm: multiple output delimiters specified\n"u8.ToArray(), invocation, 1);

        var operands = TextToolIO.ResolveOperands(args.Files, invocation.CurrentDirectory);
        return new Comm(operands, invocation.StdIn, invocation.StdOut, invocation.StdErr, args, order,
            Utf8Text.Encode(delimiter.Length == 0 ? "\0" : delimiter));
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        using var memory = new MemoryCapacity(host.MemoryBudget, 0);
        var retainedRecordBytes = new long[2];
        var counts = _args.Total ? new long[3] : null;
        // A hidden column has no separators or record to write.
        int[] separators =
        [
            _args.SuppressFirst ? -1 : 0,
            _args.SuppressSecond ? -1 : _args.SuppressFirst ? 0 : 1,
            _args.SuppressCommon ? -1 : (_args.SuppressFirst ? 0 : 1) + (_args.SuppressSecond ? 0 : 1)
        ];
        var order = new MergeOrder(_order, ignoreCase: false);
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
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
                _terminator,
                cancellationToken)
            .ConfigureAwait(false);
        if (inputs == null)
        {
            return 1;
        }

        var sharedInput = TextToolIO.ReferToSameStandardInput(_operands);
        var borrowed = new ReadOnlyMemory<byte>[2];
        var consumed = new int[2];
        var completed = false;
        TextInputFailure? closeFailure = null;
        int operationExitCode;
        try
        {
            operationExitCode = await ProcessInputsAsync().ConfigureAwait(false);
            completed = true;
        }
        finally
        {
            CommitPrefix(0);
            CommitPrefix(1);
            closeFailure = await TextToolIO.CloseInputsAsync(host, inputs, output, completed).ConfigureAwait(false);
        }
        if (closeFailure is { } closed)
        {
            await diagnostics.WriteAsync(
                ShellToolErrors.FormatPathError("comm", closed.Input.DisplayName, closed.Error), output, cancellationToken).ConfigureAwait(false);
            return 1;
        }
        return operationExitCode;

        async Task<int> ProcessInputsAsync()
        {
            var left = await ReadRecordAsync(0).ConfigureAwait(false);
            var right = await ReadRecordAsync(1).ConfigureAwait(false);
            while (output.IsOpen && !order.ShouldStop && (left.HasValue || right.HasValue))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var comparison = !left.HasValue ? 1 : !right.HasValue ? -1
                    : order.Compare(left.Value.Content, right.Value.Content);
                var column = comparison < 0 ? CommColumn.First : comparison > 0 ? CommColumn.Second : CommColumn.Common;
                order.SawUnpaired |= column != CommColumn.Common;
                if (counts != null)
                    counts[(int)column]++;
                var prefix = separators[(int)column];
                if (prefix >= 0)
                {
                    var record = comparison > 0 ? right.GetValueOrDefault() : left.GetValueOrDefault();
                    if (prefix != 0 || !output.TryWriteRecord(record.Content.Span, _terminator))
                        await WriteDelimitedAsync(record, prefix).ConfigureAwait(false);
                }
                if (comparison <= 0 && output.IsOpen)
                {
                    if (!TryAdvance(0, out left))
                        left = await ReadRecordAsync(0).ConfigureAwait(false);
                    else if (order.TryReportDisorder(0))
                        await ReportDisorderAsync(0).ConfigureAwait(false);
                }
                if (comparison >= 0 && output.IsOpen && !order.ShouldStop)
                {
                    if (!TryAdvance(1, out right))
                        right = await ReadRecordAsync(1).ConfigureAwait(false);
                    else if (order.TryReportDisorder(1))
                        await ReportDisorderAsync(1).ConfigureAwait(false);
                }
            }

            var readFailed = TextToolIO.HasReadFailure(inputs);
            if (counts != null && !order.ShouldStop && !sharedInput && !readFailed && output.IsOpen)
            {
                foreach (var count in counts)
                {
                    await output.WriteAsync(NumberFormatting.FormatNumber(count)).ConfigureAwait(false);
                    await output.WriteAsync(_delimiter).ConfigureAwait(false);
                }
                await output.WriteAsync("total"u8.ToArray()).ConfigureAwait(false);
                await output.WriteByteAsync(_terminator).ConfigureAwait(false);
            }
            await output.FlushAsync().ConfigureAwait(false);
            diagnostics.Observe(_stdOut, output.Result);
            if (readFailed && diagnostics.Result.CanAcceptMore)
                await TextToolIO.ReportRecordReadFailuresAsync(host, inputs, _stdErr, "comm", cancellationToken)
                    .ConfigureAwait(false);
            if (!readFailed && !order.ShouldStop)
            {
                // GNU consumes the shared stream in pairs and diagnoses the second use at EOF.
                // Keep the host's stdin borrowed even in this failure case.
                if (sharedInput)
                    await diagnostics.WriteAsync("comm: -: Operation not permitted\n", cancellationToken).ConfigureAwait(false);
                else if (order.HasError)
                    await diagnostics.WriteAsync("comm: input is not in sorted order\n", cancellationToken).ConfigureAwait(false);
            }
            return output.Result.IsError || readFailed || order.HasError || sharedInput ? 1 : 0;
        }

        bool TryAdvance(int index, out DelimitedRecord? record)
        {
            var window = borrowed[index];
            var end = window.Span.IndexOf(_terminator);
            if (end < 0)
            {
                record = null;
                return false;
            }
            var content = window[..end];
            order.Observe(index, content);
            borrowed[index] = window[(end + 1)..];
            consumed[index] += end + 1;
            record = new DelimitedRecord(content, true);
            return true;
        }

        // An independent input keeps the same borrow until refill or close. Commit its
        // consumed prefix once per window, including on early stop. Shared stdin never
        // enters this path because the other input must see each advancement immediately.
        void CommitPrefix(int index)
        {
            if (consumed[index] == 0)
                return;
            inputs[index].GetRecordReader(DelimitedRecordStorage.Retained).SkipBufferedRecords(consumed[index]);
            consumed[index] = 0;
        }

        async ValueTask<DelimitedRecord?> ReadRecordAsync(int index)
        {
            CommitPrefix(index);
            var reader = inputs[index].GetRecordReader(DelimitedRecordStorage.Retained);
            // The two current records overlap the new read. Refund older records, but retain
            // both readers' raw buffers and the same backing-capacity estimate used by diff.
            memory.Resize((long)retainedRecordBytes.Length * DelimitedRecordReader.RawReadBufferMemoryBytes
                + retainedRecordBytes[0] + retainedRecordBytes[1]);
            var record = await reader.ReadNextAsync().ConfigureAwait(false);
            retainedRecordBytes[index] = record is { } value
                ? DelimitedRecordReader.GetRetainedMemoryBytes(value.Content) : 0;
            // GNU checks when the input advances. If the first unmatched
            // record is also the last, EOF checks its incoming transition.
            // Otherwise a successful read replaces that transition.
            if (record is { } current)
            {
                order.Observe(index, current.Content);
                if (!sharedInput)
                {
                    // The preceding key must survive until the next order check. Leave one
                    // complete record for the copying reader before it can release its borrow.
                    var bytes = reader.BufferedBytes;
                    var last = bytes.IsEmpty ? -1 : bytes.Span[..^1].LastIndexOf(_terminator);
                    borrowed[index] = last > 0 ? bytes[..last] : default;
                }
            }
            if (order.TryReportDisorder(index))
                await ReportDisorderAsync(index).ConfigureAwait(false);
            if (record == null)
                order.Release(index);
            return record;
        }

        async ValueTask ReportDisorderAsync(int index)
        {
            await diagnostics.WriteAsync(Utf8Text.Encode($"comm: file {index + 1} is not in sorted order\n"),
                output, cancellationToken).ConfigureAwait(false);
        }

        async ValueTask WriteDelimitedAsync(DelimitedRecord record, int separators)
        {
            for (var index = 0; index < separators; index++)
                await output.WriteAsync(_delimiter).ConfigureAwait(false);
            await output.WriteAsync(record.Content).ConfigureAwait(false);
            await output.WriteByteAsync(_terminator).ConfigureAwait(false);
        }
    }

    private enum CommColumn
    {
        First,
        Second,
        Common
    }
}
