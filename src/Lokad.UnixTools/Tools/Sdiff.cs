using System;
using System.Linq;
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

[Arguments("Displays two files side by side.")]
public partial record SdiffArgs
{
    [Argument("Input files.", Name = "file")]
    public RawShellPath[] Files { get; init; } = [];
}

/// <summary>Formats a side-by-side line comparison.</summary>
public sealed class Sdiff : IShellTool
{
    private const int ColumnWidth = 63;
    private static readonly ReadOnlyMemory<byte> HelpMessage = Utf8Text.Encode("""
        Usage: sdiff FILE1 FILE2
        Display a side-by-side comparison of two files.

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
        FileDescriptor stdErr)
    {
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

        var operands = TextToolIO.ResolveOperands(args.Files, invocation.CurrentDirectory);
        return new Sdiff(operands, invocation.StdIn, invocation.StdOut, invocation.StdErr);
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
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
        int? earlyExitCode;
        try
        {
            earlyExitCode = await ReadInputsAsync().ConfigureAwait(false);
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
        if (earlyExitCode is { } exitCode)
            return exitCode;

        async Task<int?> ReadInputsAsync()
        {
            if (TextToolIO.ReferToSameStandardInput(_operands))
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
            var leftContent = left?.Content ?? ReadOnlyMemory<byte>.Empty;
            var leftColumn = Truncate(
                leftContent,
                ColumnWidth,
                startingColumn: 0,
                cancellationToken: cancellationToken);
            var rightColumn = columnsHaveEqualContent && leftContent.Span.IndexOf((byte)'\t') < 0
                ? leftColumn
                : Truncate(
                    right?.Content ?? ReadOnlyMemory<byte>.Empty,
                    ColumnWidth,
                    startingColumn: ColumnWidth + 3,
                    cancellationToken: cancellationToken);
            var paddingLength = ColumnWidth - leftColumn.Width;
            if (left is { HasTerminator: true } && right is { HasTerminator: false })
                marker = (byte)'/';
            else if (left is { HasTerminator: false } && right is { HasTerminator: true })
                marker = (byte)'\\';

            await output.WriteAsync(leftColumn.Content).ConfigureAwait(false);
            await output.WriteRepeatedByteAsync((byte)' ', paddingLength + 1).ConfigureAwait(false);
            await output.WriteByteAsync(marker).ConfigureAwait(false);
            await output.WriteByteAsync((byte)' ').ConfigureAwait(false);
            await output.WriteAsync(rightColumn.Content).ConfigureAwait(false);
            if (left is { HasTerminator: true } || right is { HasTerminator: true })
                await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
        }

        static ColumnSlice Truncate(
            ReadOnlyMemory<byte> content,
            int maximumWidth,
            int startingColumn,
            CancellationToken cancellationToken)
        {
            var consumed = 0;
            var width = 0;
            while (consumed < content.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var value = content.Span[consumed];
                if (value < 0x80)
                {
                    var asciiWidth = value == (byte)'\t'
                        ? 8 - (startingColumn + width) % 8
                        : 1;
                    if (width + asciiWidth > maximumWidth)
                        break;

                    consumed++;
                    width += asciiWidth;
                    continue;
                }

                var status = Rune.DecodeFromUtf8(content.Span[consumed..], out var rune, out var runeLength);
                if (status != OperationStatus.Done)
                {
                    runeLength = 1;
                }

                var runeWidth = status == OperationStatus.Done
                    ? TextDisplayWidth.GetWidth(rune)
                    : 1;
                if (width + runeWidth > maximumWidth)
                {
                    break;
                }

                consumed += runeLength;
                width += runeWidth;
            }

            return new ColumnSlice(content[..consumed], width);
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

    private readonly record struct ColumnSlice(ReadOnlyMemory<byte> Content, int Width);
}
