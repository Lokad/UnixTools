using System;
using System.Globalization;
using System.Buffers;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

internal interface ISideBySideOptions : IDiffOptions
{
    bool SuppressCommon { get; }
    bool ExpandTabs { get; }
    bool LeftColumn { get; }
    bool Text { get; }
}

internal sealed class SideBySideComparison
{
    private readonly int _rightStart;
    private readonly int _columnWidth;
    private readonly int _markerColumn;
    private readonly IReadOnlyList<TextInputOperand> _operands;
    private readonly FileDescriptor _stdIn;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;

    private readonly string _command;
    private readonly IReadOnlyList<string> _labels;
    private readonly ISideBySideOptions _args;

    internal SideBySideComparison(
        string command,
        IReadOnlyList<string> labels,
        IReadOnlyList<TextInputOperand> operands,
        FileDescriptor stdIn,
        FileDescriptor stdOut,
        FileDescriptor stdErr,
        ISideBySideOptions args,
        int width)
    {
        _command = command;
        _labels = labels;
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

    internal static bool TryWidth(IReadOnlyList<string> values, out int width, out string error)
    {
        width = 130;
        error = "";
        var assigned = false;
        foreach (var value in values)
        {
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed <= 0)
                error = "invalid width";
            else if (assigned && width != parsed)
                error = "conflicting width options";
            if (error.Length > 0)
                return false;
            width = parsed;
            assigned = true;
        }
        return true;
    }

    internal async Task<int> ExecuteAsync(IShellHost host, DiffComparison rules, CancellationToken cancellationToken)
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
                _command,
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
            comparison = await TextToolIO.TryCompareAsBytesAsync(host, inputs, mode, _stdErr, _command,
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
                ShellToolErrors.FormatPathError(_command, closed.Input.DisplayName, closed.Error), output, cancellationToken).ConfigureAwait(false);
            return 2;
        }
        if (comparison.HasValue)
        {
            if (failed || comparison == ByteComparisonKind.Equal)
                return failed ? 2 : 0;
            return await TextToolIO.ReportComparisonAsync(output, DisplayName(0), DisplayName(1),
                ComparisonMessage.BinaryDifference).ConfigureAwait(false);
        }
        if (earlyExitCode is { } exitCode)
            return exitCode;

        ReadOnlyMemory<byte> DisplayName(int index) =>
            index < _labels.Count ? Utf8Text.Encode(_labels[index]) : inputs[index].DisplayName;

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
                            common: true)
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
                   && rules.Comparer.Equals(leftRecord, rightRecord))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await WriteRowAsync(
                        leftRecord,
                        rightRecord,
                        marker: (byte)' ',
                        common: true)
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
            rules.Comparer,
            cancellationToken);
        var index = 0;
        var different = false;
        var leftStart = 0;
        var rightStart = 0;
        while (output.IsOpen && index < operations.Count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (operations[index].Kind == SequenceDiffKind.Equal)
            {
                index++;
                continue;
            }

            var hunkStart = index;
            while (index < operations.Count && operations[index].Kind != SequenceDiffKind.Equal)
            {
                cancellationToken.ThrowIfCancellationRequested();
                index++;
            }

            if (rules.IgnoreChanges(operations, hunkStart, index))
                continue;
            different = true;
            var first = operations[hunkStart];
            await WriteCommonAsync(first.OriginalIndex, first.CurrentIndex).ConfigureAwait(false);
            leftStart = index == operations.Count ? original.Count : operations[index].OriginalIndex;
            rightStart = index == operations.Count ? current.Count : operations[index].CurrentIndex;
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
                        common: false)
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
                        common: false)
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
                        common: false)
                    .ConfigureAwait(false);
                inserted = ReadNextOperation(
                    operations,
                    index,
                    SequenceDiffKind.Insert,
                    cancellationToken,
                    ref insertedCursor);
            }
        }

        await WriteCommonAsync(original.Count, current.Count).ConfigureAwait(false);
        await output.FlushAsync().ConfigureAwait(false);
        return output.Result.IsError ? 2 : different ? 1 : 0;

        // Ignored changes belong to the common region extending to the next visible
        // change. Pair up each side in order and mark any remaining common lines.
        async Task WriteCommonAsync(int leftEnd, int rightEnd)
        {
            if (_args.SuppressCommon)
                return;
            while (output.IsOpen && (leftStart < leftEnd || rightStart < rightEnd))
            {
                cancellationToken.ThrowIfCancellationRequested();
                DelimitedRecord? left = leftStart < leftEnd ? original[leftStart++] : null;
                DelimitedRecord? right = rightStart < rightEnd ? current[rightStart++] : null;
                var marker = left == null ? ')' : right == null ? '(' : ' ';
                await WriteRowAsync(left, right, (byte)marker, common: true).ConfigureAwait(false);
            }
        }

        ValueTask<bool> ReportReadFailuresAsync() =>
            TextToolIO.ReportRecordReadFailuresAsync(
                host, inputs, _stdOut, output.Result, _stdErr, _command, cancellationToken);

        async Task WriteRowAsync(
            DelimitedRecord? left,
            DelimitedRecord? right,
            byte marker,
            bool common)
        {
            if (common && (_args.SuppressCommon || _args.LeftColumn && !left.HasValue))
                return;
            var leftContent = left is { } a ? rules.Comparer.GetLineContent(a) : default;
            var rightContent = right is { } b ? rules.Comparer.GetLineContent(b) : default;
            var leftColumn = await WriteColumnAsync(leftContent, 0).ConfigureAwait(false);
            if (common && _args.LeftColumn)
                marker = (byte)'(';
            else if (!common && left is { HasTerminator: true } && right is { HasTerminator: false })
                marker = (byte)'/';
            else if (!common && left is { HasTerminator: false } && right is { HasTerminator: true })
                marker = (byte)'\\';

            var position = leftColumn.Width;
            if (marker != (byte)' ')
            {
                await PadAsync(position, _markerColumn).ConfigureAwait(false);
                await output.WriteByteAsync(marker).ConfigureAwait(false);
                position = _markerColumn + 1;
            }

            if (!rightContent.IsEmpty && !(common && _args.LeftColumn))
            {
                await PadAsync(position, _rightStart).ConfigureAwait(false);
                if (common && !leftColumn.Rewritten && leftContent.Span.SequenceEqual(rightContent.Span))
                    await output.WriteAsync(leftColumn.Content).ConfigureAwait(false);
                else
                    await WriteColumnAsync(rightContent, _rightStart).ConfigureAwait(false);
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
