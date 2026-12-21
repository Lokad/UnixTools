using System;
using System.Globalization;
using System.Buffers;
using System.Collections.Generic;
using System.Text;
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

[Arguments("Displays two files side by side.", ShortOptionSyntax = ShortOptionSyntax.AttachedValues,
    AllowSingleDashLongOptions = false)]
public partial record SdiffArgs
{
    [Argument("Suppress common lines.", Short = 's', Long = "suppress-common-lines", AllowRepeated = true)]
    public bool SuppressCommon { get; init; }

    [Argument("Maximum display width.", Short = 'w', Long = "width", ConsumeNextValueVerbatim = true)]
    public string[] Widths { get; init; } = [];

    [Argument("Treat binary inputs as text.", Short = 'a', Long = "text", AllowRepeated = true)]
    public bool Text { get; init; }

    [Argument("Expand tabs to spaces.", Short = 't', Long = "expand-tabs", AllowRepeated = true)]
    public bool ExpandTabs { get; init; }

    [Argument("Input files.", Name = "file")]
    public RawShellPath[] Files { get; init; } = [];
}

/// <summary>Formats a side-by-side line comparison.</summary>
public sealed class Sdiff : IShellTool
{
    private readonly SdiffArgs _args;
    private readonly int _rightStart;
    private readonly int _columnWidth;
    private readonly int _markerColumn;
    private static readonly ReadOnlyMemory<byte> HelpMessage = Utf8Text.Encode("""
        Usage: sdiff [OPTION]... FILE1 FILE2
        Display a side-by-side comparison of two files.

          -s, --suppress-common-lines  omit equal rows
          -w, --width=NUM              maximum display width (default 130)
          -t, --expand-tabs            expand tabs to spaces
          -a, --text                   treat binary inputs as text
              --help  display this help and exit
        """);

    private readonly IReadOnlyList<TextInputOperand> _operands;
    private readonly FileDescriptor _stdIn;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;

    private Sdiff(
        IReadOnlyList<TextInputOperand> operands,
        FileDescriptor stdIn,
        FileDescriptor stdOut,
        FileDescriptor stdErr,
        SdiffArgs args,
        int width)
    {
        _args = args;
        // Leave at least three columns for the gutter. With tabs the right column
        // starts at the nearest tab stop so tabs in either input align naturally.
        _rightStart = (int)Math.Min(width, args.ExpandTabs ? (width + 4L) / 2 : Math.Max(8, (width + 11L) / 16 * 8));
        _columnWidth = Math.Max(0, Math.Min(_rightStart - 3, width - _rightStart));
        _markerColumn = (_columnWidth + _rightStart - 1) / 2;
        _operands = operands;
        _stdIn = stdIn;
        _stdOut = stdOut;
        _stdErr = stdErr;
    }

    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (invocation.CommandName is not "sdiff" && !invocation.CommandName.EndsWith("/sdiff"))
        {
            return null;
        }

        if (invocation.Arguments.Count == 1 && invocation.Arguments[0].Bytes.Span.SequenceEqual("--help"u8))
        {
            return new TextToolHelp(HelpMessage, invocation.StdOut, failureExitCode: 2);
        }

        SdiffArgs args;
        try
        {
            if (!invocation.TryGetTextArguments(out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            args = Parser.Parse<SdiffArgs>(textArguments);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"sdiff: {ex.Message}\n"), invocation, 2);
        }

        if (args.Files.Length != 2)
        {
            return new Error(Utf8Text.Encode("sdiff: expected exactly two file operands\n"), invocation, 2);
        }

        int? width = null;
        foreach (var value in args.Widths)
        {
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed <= 0)
                return new Error(Utf8Text.Encode("sdiff: invalid width\n"), invocation, 2);
            if (width.HasValue && width != parsed)
                return new Error(Utf8Text.Encode("sdiff: conflicting width options\n"), invocation, 2);
            width = parsed;
        }
        var operands = TextToolIO.ResolveOperands(args.Files, invocation.CurrentDirectory);
        return new Sdiff(operands, invocation.StdIn, invocation.StdOut, invocation.StdErr, args, width ?? 130);
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        var sameInput = TextToolIO.ReferToSameStandardInput(_operands);
        if (sameInput && _args.SuppressCommon)
            return 0;
        using var budget = new TextDiffMemoryBudget(host.MemoryBudget);
        using var output = new ShellOutputBuffer(host, _stdOut, cancellationToken);
        var inputs = await TextToolIO.OpenInputsAsync(
                host,
                _operands,
                _stdIn,
                _stdOut,
                _stdErr,
                "sdiff",
                TextInputErrorMode.Report,
                budget.Reserve,
                cancellationToken)
            .ConfigureAwait(false);
        if (inputs == null)
        {
            return 2;
        }

        List<DelimitedRecord> original = [];
        List<DelimitedRecord> current = [];
        var failed = false;
        TextInputFailure? closeFailure = null;
        ByteComparisonKind? comparison;
        int? earlyExitCode;
        try
        {
            var mode = _args.Text ? DiffInputMode.ForceText : DiffInputMode.DetectBinary;
            comparison = await TextToolIO.TryCompareAsBytesAsync(host, inputs, mode, _stdErr, "sdiff",
                cancellationToken).ConfigureAwait(false);
            failed = comparison == ByteComparisonKind.Incomplete;
            earlyExitCode = comparison.HasValue ? null : await ReadInputsAsync().ConfigureAwait(false);
        }
        catch (MemoryBudgetExceededException exception)
        {
            failed = true;
            await output.FlushAsync().ConfigureAwait(false);
            await new ShellDiagnosticWriter(host, _stdErr).WriteAsync(
                Utf8Text.Encode(exception.Message), output, cancellationToken).ConfigureAwait(false);
            return 2;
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
                ShellToolErrors.FormatPathError("sdiff", closed.Input.DisplayName, closed.Error), output, cancellationToken).ConfigureAwait(false);
            return 2;
        }
        if (comparison.HasValue)
        {
            if (failed || comparison == ByteComparisonKind.Equal)
                return failed ? 2 : 0;
            return await TextToolIO.ReportComparisonAsync(output, inputs[0].DisplayName, inputs[1].DisplayName,
                ComparisonMessage.BinaryDifference).ConfigureAwait(false);
        }
        if (earlyExitCode is { } exitCode)
            return exitCode;

        async Task<int?> ReadInputsAsync()
        {
            if (sameInput)
            {
                while (output.IsOpen && await inputs[0].ReadRecordAsync().ConfigureAwait(false) is { } record)
                {
                    await WriteRowAsync(
                            record,
                            record,
                            marker: (byte)' ',
                            columnsHaveEqualContent: true)
                        .ConfigureAwait(false);
                    budget.ResetForStreamingPrefix(DelimitedRecordReader.GetRetainedMemoryBytes(record.Content), 0);
                }

                await output.FlushAsync().ConfigureAwait(false);
                var readFailed = await ReportReadFailuresAsync().ConfigureAwait(false);
                return output.Result.IsError || readFailed ? 2 : 0;
            }

            var left = await inputs[0].ReadRecordAsync().ConfigureAwait(false);
            var right = await inputs[1].ReadRecordAsync().ConfigureAwait(false);
            while (output.IsOpen
                   && left is { } leftRecord
                   && right is { } rightRecord
                   && DelimitedRecordEqualityComparer.Instance.Equals(leftRecord, rightRecord))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await WriteRowAsync(
                        leftRecord,
                        rightRecord,
                        marker: (byte)' ',
                        columnsHaveEqualContent: true)
                    .ConfigureAwait(false);

                if (!output.IsOpen)
                    break;

                budget.ResetForStreamingPrefix(DelimitedRecordReader.GetRetainedMemoryBytes(leftRecord.Content)
                    + DelimitedRecordReader.GetRetainedMemoryBytes(rightRecord.Content), 0);
                left = await inputs[0].ReadRecordAsync().ConfigureAwait(false);
                right = await inputs[1].ReadRecordAsync().ConfigureAwait(false);
            }

            if (!output.IsOpen)
                return output.Result.IsError ? 2 : 1;

            if (!left.HasValue && !right.HasValue)
            {
                await output.FlushAsync().ConfigureAwait(false);
                var readFailed = await ReportReadFailuresAsync().ConfigureAwait(false);
                return output.Result.IsError || readFailed ? 2 : 0;
            }

            original = [];
            current = [];
            await TextToolIO.ReadRemainingRecordsAsync(
                    inputs[0],
                    inputs[1],
                    left,
                    right,
                    original,
                    current,
                    budget)
                .ConfigureAwait(false);
            if (await ReportReadFailuresAsync().ConfigureAwait(false))
                return 2;
            return null;
        }

        var operations = SequenceDiff.BuildOperations(
            original,
            current,
            DelimitedRecordEqualityComparer.Instance,
            cancellationToken);
        var index = 0;
        while (output.IsOpen && index < operations.Count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (operations[index].Kind == SequenceDiffKind.Equal)
            {
                await WriteRowAsync(
                        operations[index].Value,
                        operations[index].Value,
                        marker: (byte)' ',
                        columnsHaveEqualContent: true)
                    .ConfigureAwait(false);
                index++;
                continue;
            }

            var hunkStart = index;
            while (index < operations.Count && operations[index].Kind != SequenceDiffKind.Equal)
            {
                cancellationToken.ThrowIfCancellationRequested();
                index++;
            }

            var deletedCursor = hunkStart;
            var insertedCursor = hunkStart;
            var deleted = ReadNextOperation(
                operations,
                index,
                SequenceDiffKind.Delete,
                cancellationToken,
                ref deletedCursor);
            var inserted = ReadNextOperation(
                operations,
                index,
                SequenceDiffKind.Insert,
                cancellationToken,
                ref insertedCursor);
            while (output.IsOpen && deleted.HasValue && inserted.HasValue)
            {
                await WriteRowAsync(
                        deleted.Value,
                        inserted.Value,
                        marker: (byte)'|',
                        columnsHaveEqualContent: false)
                    .ConfigureAwait(false);
                deleted = ReadNextOperation(
                    operations,
                    index,
                    SequenceDiffKind.Delete,
                    cancellationToken,
                    ref deletedCursor);
                inserted = ReadNextOperation(
                    operations,
                    index,
                    SequenceDiffKind.Insert,
                    cancellationToken,
                    ref insertedCursor);
            }

            while (output.IsOpen && deleted.HasValue)
            {
                await WriteRowAsync(
                        deleted.Value,
                        null,
                        marker: (byte)'<',
                        columnsHaveEqualContent: false)
                    .ConfigureAwait(false);
                deleted = ReadNextOperation(
                    operations,
                    index,
                    SequenceDiffKind.Delete,
                    cancellationToken,
                    ref deletedCursor);
            }

            while (output.IsOpen && inserted.HasValue)
            {
                await WriteRowAsync(
                        null,
                        inserted.Value,
                        marker: (byte)'>',
                        columnsHaveEqualContent: false)
                    .ConfigureAwait(false);
                inserted = ReadNextOperation(
                    operations,
                    index,
                    SequenceDiffKind.Insert,
                    cancellationToken,
                    ref insertedCursor);
            }
        }

        await output.FlushAsync().ConfigureAwait(false);
        return output.Result.IsError ? 2 : 1;

        ValueTask<bool> ReportReadFailuresAsync() =>
            TextToolIO.ReportRecordReadFailuresAsync(
                host, inputs, _stdOut, output.Result, _stdErr, "sdiff", cancellationToken);

        async Task WriteRowAsync(
            DelimitedRecord? left,
            DelimitedRecord? right,
            byte marker,
            bool columnsHaveEqualContent)
        {
            if (columnsHaveEqualContent && _args.SuppressCommon)
                return;

            var leftContent = left?.Content ?? ReadOnlyMemory<byte>.Empty;
            var leftColumn = await WriteColumnAsync(leftContent, 0).ConfigureAwait(false);
            if (left is { HasTerminator: true } && right is { HasTerminator: false })
                marker = (byte)'/';
            else if (left is { HasTerminator: false } && right is { HasTerminator: true })
                marker = (byte)'\\';

            var position = leftColumn.Width;
            if (marker != (byte)' ')
            {
                await PadAsync(position, _markerColumn).ConfigureAwait(false);
                await output.WriteByteAsync(marker).ConfigureAwait(false);
                position = _markerColumn + 1;
            }

            if (right is { Content.IsEmpty: false } rightRecord)
            {
                await PadAsync(position, _rightStart).ConfigureAwait(false);
                if (columnsHaveEqualContent && !leftColumn.Rewritten)
                    await output.WriteAsync(leftColumn.Content).ConfigureAwait(false);
                else
                    await WriteColumnAsync(rightRecord.Content, _rightStart).ConfigureAwait(false);
            }
            if (left is { HasTerminator: true } || right is { HasTerminator: true })
                await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
        }

        async ValueTask PadAsync(int position, int target)
        {
            if (!_args.ExpandTabs && target / 8 > position / 8)
            {
                await output.WriteRepeatedByteAsync((byte)'\t', target / 8 - position / 8).ConfigureAwait(false);
                position = target / 8 * 8;
            }
            await output.WriteRepeatedByteAsync((byte)' ', target - position).ConfigureAwait(false);
        }

        async ValueTask<ColumnSlice> WriteColumnAsync(ReadOnlyMemory<byte> content, int start)
        {
            var pending = 0;
            var consumed = 0;
            var width = 0;
            while (output.IsOpen && consumed < content.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var value = content.Span[consumed];
                var length = 1;
                var advance = value switch
                {
                    (byte)'\t' => 8 - width % 8,
                    (byte)'\r' => -width,
                    (byte)'\b' => width > 0 ? -1 : 0,
                    < 32 or 127 => 0,
                    _ => 1
                };
                if (value >= 0x80)
                {
                    if (Rune.DecodeFromUtf8(content.Span[consumed..], out var rune, out length) == OperationStatus.Done)
                        advance = TextDisplayWidth.GetWidth(rune);
                    else
                        length = 1;
                }
                if (width + advance > _columnWidth)
                    break;

                if (value == (byte)'\r' || value == (byte)'\t' && _args.ExpandTabs)
                {
                    await output.WriteAsync(content[pending..consumed]).ConfigureAwait(false);
                    if (value == (byte)'\r')
                    {
                        await output.WriteByteAsync(value).ConfigureAwait(false);
                        await PadAsync(0, start).ConfigureAwait(false);
                    }
                    else
                        await output.WriteRepeatedByteAsync((byte)' ', advance).ConfigureAwait(false);
                    pending = consumed + 1;
                }
                consumed += length;
                width += advance;
            }
            await output.WriteAsync(content[pending..consumed]).ConfigureAwait(false);
            return new ColumnSlice(content[..consumed], width, Rewritten: pending > 0);
        }

        static DelimitedRecord? ReadNextOperation(
            IReadOnlyList<SequenceDiffOperation<DelimitedRecord>> operations,
            int end,
            SequenceDiffKind kind,
            CancellationToken cancellationToken,
            ref int cursor)
        {
            while (cursor < end)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var operation = operations[cursor];
                cursor++;
                if (operation.Kind == kind)
                    return operation.Value;
            }

            return null;
        }
    }

    private readonly record struct ColumnSlice(ReadOnlyMemory<byte> Content, int Width, bool Rewritten);
}
