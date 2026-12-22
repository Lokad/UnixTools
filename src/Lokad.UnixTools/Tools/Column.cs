using System;
using System.Globalization;
using System.Linq;
using System.Buffers;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.Cli;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

[Arguments("Formats input into columns or an aligned table.", ShortOptionSyntax = ShortOptionSyntax.AttachedValues, AllowSingleDashLongOptions = false)]
public partial record ColumnArgs
{
    [Argument("Split fields and align them as a table.", Short = 't', Long = "table", AllowRepeated = true)]
    public bool Table { get; init; }

    [Argument("Keep empty input lines.", Short = 'L', Long = "keep-empty-lines", AllowRepeated = true)]
    public bool KeepEmptyLines { get; init; }

    [Argument("Characters separating table fields.", Short = 's', Long = "separator")]
    public string? Separator { get; init; }

    [Argument("String separating output table columns.", Short = 'o', Long = "output-separator")]
    public string? OutputSeparator { get; init; }

    [Argument("Fill rows before columns.", Short = 'x', Long = "fillrows", AllowRepeated = true)]
    public bool FillRows { get; init; }

    [Argument("Output width in columns (default 80). Zero or unlimited disables wrapping.",
        Short = 'c', Long = "output-width", ConsumeNextValueVerbatim = true)]
    public string[] OutputWidths { get; init; } = [];

    [Argument("Input files; use - for standard input.", Name = "file")]
    public RawShellPath[] Files { get; init; } = [];
}

/// <summary>Formats UTF-8 records into deterministic columns or an aligned table.</summary>
/// <remarks>
/// Rows are retained once because both layouts require widths before rendering. Fields cache their
/// widths, and rendering reuses one UTF-8 buffer. A conservative reservation from the shared governor spans
/// all input files, covering reader buffers, decoded text, rows, fields and collection growth.
/// Exhausting it stops the command before rendering. Rendering work follows output size, including padding.
/// Alignment uses decoded UTF-16 code-unit lengths, not terminal-cell widths; wide and combining
/// glyphs therefore follow deterministic string layout rather than terminal-specific rendering.
/// </remarks>
public sealed class Column : IShellTool
{
    private const int DefaultOutputWidthInCodeUnits = 80;
    private const int TabWidth = 8;
    // Includes the 64 KiB output buffer and fixed bookkeeping.
    private const int FixedWorkspaceBytes = 128 * 1024;
    private const int ArrayHeaderBytes = 32;
    // Both row structs fit in 16 bytes. Allow for string headers, all old/new list arrays
    // during geometric growth, their headers, and the initial four-element capacity.
    private const int RetainedRowOverheadBytes = 128;
    private const int FieldMemoryBytes = 3 * sizeof(int);
    // Covers the initial four-int array plus its header, and subsequent geometric growth.
    private const int WidthMemoryBytes = 48;
    private static readonly ReadOnlyMemory<byte> StandardInputDisplay = "standard input"u8.ToArray();
    private readonly IReadOnlyList<TextInputOperand> _inputs;
    private readonly SearchValues<char>? _separators;
    private readonly string _outputSeparator;
    private readonly bool _table;
    private readonly bool _keepEmptyLines;
    private readonly int _outputWidth;
    private readonly bool _fillRows;
    private readonly FileDescriptor _stdIn;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;

    private Column(
        IReadOnlyList<TextInputOperand> inputs,
        ColumnArgs args,
        int outputWidth,
        CommandInvocation invocation)
    {
        _inputs = inputs;
        _separators = args.Table && args.Separator != null ? SearchValues.Create(args.Separator) : null;
        _outputSeparator = args.OutputSeparator ?? "  ";
        _table = args.Table;
        _keepEmptyLines = args.KeepEmptyLines;
        _fillRows = args.FillRows;
        _outputWidth = outputWidth;
        _stdIn = invocation.StdIn;
        _stdOut = invocation.StdOut;
        _stdErr = invocation.StdErr;
    }

    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (invocation.CommandName is not ("column" or "/usr/bin/column"))
        {
            return null;
        }

        ColumnArgs args;
        try
        {
            if (!invocation.TryGetTextArguments(out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            args = Parser.Parse<ColumnArgs>(textArguments);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"column: {ex.Message}\n"), invocation, 1);
        }

        if (args.Table && args.FillRows)
            return new Error(Utf8Text.Encode("column: options --fillrows and --table cannot be combined\n"), invocation, 1);
        var width = DefaultOutputWidthInCodeUnits;
        foreach (var requested in args.OutputWidths)
        {
            if (requested == "unlimited")
                width = 0;
            else if (!int.TryParse(requested, NumberStyles.None, CultureInfo.InvariantCulture, out width))
                return new Error(Utf8Text.Encode($"column: invalid columns argument: '{requested}'\n"), invocation, 1);
        }

        IReadOnlyList<TextInputOperand> inputs;
        try
        {
            inputs = args.Files.Length == 0
                ? [TextInputOperand.StandardInput]
                : TextToolIO.ResolveOperands(args.Files, invocation.CurrentDirectory);
        }
        catch (ShellPathException ex)
        {
            return new Error(Utf8Text.Encode($"column: {ex.Message}\n"), invocation, 1);
        }

        return new Column(inputs, args, width, invocation);
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        using var memory = new MemoryCapacity(host.MemoryBudget, FixedWorkspaceBytes);
        var tableRows = new List<ColumnRow>();
        var columnValues = new List<ColumnValue>();
        var widths = new List<int>();
        using var output = new ShellOutputBuffer(host, _stdOut, cancellationToken);
        var hadError = false;
        var skippedInput = false;
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        foreach (var input in _inputs)
        {
            if (!diagnostics.CanWriteTo(_stdOut))
                return 1;

            var inputDisplay = input.Path is { } displayedInput
                ? displayedInput.Display
                : StandardInputDisplay;
            var descriptor = _stdIn;
            var closeDescriptor = false;
            if (input.Path is { } inputPath)
            {
                var opened = await host.OpenFileAsync(
                        inputPath.Lookup, cancellationToken)
                    .ConfigureAwait(false);
                if (opened.FileDescriptor is not { } openedDescriptor)
                {
                    await ReportErrorAsync(ShellToolErrors.FormatPathError(
                            "column", inputPath.Display, opened.Error))
                        .ConfigureAwait(false);
                    // util-linux reports skipped operands but returns success
                    // if another operand contributed rows. Read/close errors
                    // on an opened descriptor still fail the command.
                    skippedInput = true;
                    continue;
                }

                descriptor = openedDescriptor;
                closeDescriptor = true;
            }

            InputProcessingResult result;
            var failed = false;
            try
            {
                result = await ReadRowsAsync(descriptor).ConfigureAwait(false);
                failed = result.Read.IsError || result.Rejection != InputRejection.None;
            }
            catch
            {
                failed = true;
                throw;
            }
            finally
            {
                if (closeDescriptor)
                {
                    var closeError = await host.CloseOwnedDescriptorAsync(descriptor, operationFailed: failed || hadError).ConfigureAwait(false);
                    if (closeError is { } closeFailure)
                    {
                        hadError = true;
                        await ReportErrorAsync(ShellToolErrors.FormatReadError("column", inputDisplay, closeFailure)).ConfigureAwait(false);
                    }
                }
            }

            hadError |= failed;
            if (result.Rejection == InputRejection.MemoryLimitExceeded)
            {
                await ReportErrorAsync("column: shared memory budget exhausted\n"u8.ToArray())
                    .ConfigureAwait(false);
                return 1;
            }

            // A rejected row keeps its diagnostic even when its read also failed.
            var error = result.Rejection == InputRejection.InvalidUtf8
                ? new OperationError("invalid UTF-8 input\n")
                : result.Read.Error;
            if (error is { } detail)
            {
                await ReportErrorAsync(ShellToolErrors.FormatReadError("column", inputDisplay, detail))
                    .ConfigureAwait(false);
            }
        }

        if (!diagnostics.CanWriteTo(_stdOut))
            return 1;

        var rendered = _table
            ? await RenderTableAsync().ConfigureAwait(false)
            : await RenderColumnsAsync().ConfigureAwait(false);
        var noRows = tableRows.Count == 0 && columnValues.Count == 0;
        return rendered && !hadError && !diagnostics.Result.IsError && !(skippedInput && noRows) ? 0 : 1;

        async ValueTask<InputProcessingResult> ReadRowsAsync(FileDescriptor descriptor)
        {
            // The reader relinquishes its working buffers between operands. Rows survive until rendering.
            using var inputMemory = new MemoryCapacity(host.MemoryBudget, 0);
            using var reader = new DelimitedRecordReader(
                host,
                descriptor,
                (byte)'\n',
                DelimitedRecordStorage.Reusable,
                inputMemory.Grow,
                // Reporting follows disposal, including diagnostics aliased to this input.
                keepBorrow: true,
                cancellationToken);
            try
            {
                while (await reader.ReadNextAsync().ConfigureAwait(false) is { } record)
                {
                    // Decode before the reusable reader overwrites its LF-delimited bytes; CR is data.
                    var bytes = record.Content;
                    // Drop whitespace-only records before charging retained rows. Interior CR is data.
                    if (bytes.Span.Trim(" \t\v\f\r"u8).IsEmpty)
                    {
                        if (!_keepEmptyLines)
                            continue;
                        bytes = ReadOnlyMemory<byte>.Empty;
                    }
                    // Valid UTF-8 produces at most one UTF-16 code unit per input byte.
                    // Reserve before decoding or growing either retained-row list, including empty rows.
                    ReserveMemory(RetainedRowOverheadBytes + (long)sizeof(char) * bytes.Length);

                    string line;
                    try
                    {
                        line = Utf8Text.Decode(bytes);
                    }
                    catch (DecoderFallbackException)
                    {
                        return new InputProcessingResult(reader.ReadFailure, InputRejection.InvalidUtf8);
                    }

                    if (_table)
                    {
                        var fields = SplitFields(line, _separators);
                        while (widths.Count < fields.Count)
                            widths.Add(0);
                        for (var index = 0; index < fields.Count; index++)
                            widths[index] = Math.Max(widths[index], fields[index].TextWidth);

                        tableRows.Add(new ColumnRow(line, fields));
                    }
                    else
                    {
                        columnValues.Add(new ColumnValue(line, GetTextWidth(line)));
                    }
                }
            }
            catch (MemoryBudgetExceededException)
            {
                return new InputProcessingResult(reader.ReadFailure, InputRejection.MemoryLimitExceeded);
            }

            return new InputProcessingResult(reader.ReadFailure, InputRejection.None);
        }

        async Task<bool> RenderTableAsync()
        {
            foreach (var row in tableRows)
            {
                for (var index = 0; index < row.Fields.Count; index++)
                {
                    var field = row.Fields[index];
                    await output.WriteUtf8Async(row.Text.AsMemory(field.Start, field.Length))
                        .ConfigureAwait(false);
                    if (index >= row.Fields.Count - 1)
                        continue;

                    await output.WriteRepeatedByteAsync((byte)' ', widths[index] - field.TextWidth)
                        .ConfigureAwait(false);
                    await output.WriteUtf8Async(_outputSeparator.AsMemory())
                        .ConfigureAwait(false);
                }

                await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
                await output.FlushIfFullAsync().ConfigureAwait(false);
                if (!output.IsOpen)
                    return !output.Result.IsError;
            }

            await output.FlushAsync().ConfigureAwait(false);
            return !output.Result.IsError;
        }

        async Task<bool> RenderColumnsAsync()
        {
            if (columnValues.Count == 0)
                return true;

            var maximumWidth = 0;
            foreach (var value in columnValues)
                maximumWidth = Math.Max(maximumWidth, value.TextWidth);

            // Each column ends at the next tab stop beyond the longest entry.
            var tabs = maximumWidth / TabWidth + 1;
            var columnCount = Math.Min(columnValues.Count, Math.Max(1, _outputWidth / TabWidth / tabs));
            var rowCount = 1 + (columnValues.Count - 1) / columnCount;
            var step = _fillRows ? 1 : rowCount;
            for (var rowIndex = 0; rowIndex < rowCount; rowIndex++)
            {
                for (var columnIndex = 0; columnIndex < columnCount; columnIndex++)
                {
                    var valueIndex = _fillRows
                        ? rowIndex * columnCount + columnIndex
                        : rowIndex + columnIndex * rowCount;
                    if (valueIndex >= columnValues.Count)
                        break;

                    var value = columnValues[valueIndex];
                    await output.WriteUtf8Async(value.Text.AsMemory()).ConfigureAwait(false);
                    if (columnIndex + 1 < columnCount && valueIndex + step < columnValues.Count)
                    {
                        await output.WriteRepeatedByteAsync((byte)'\t', tabs - value.TextWidth / TabWidth)
                            .ConfigureAwait(false);
                    }
                }

                await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
                await output.FlushIfFullAsync().ConfigureAwait(false);
                if (!output.IsOpen)
                    return !output.Result.IsError;
            }

            await output.FlushAsync().ConfigureAwait(false);
            return !output.Result.IsError;
        }

        ValueTask<DescriptorWriteResult> ReportErrorAsync(ReadOnlyMemory<byte> message) =>
            diagnostics.WriteAsync(message, cancellationToken);

        IReadOnlyList<ColumnField> SplitFields(string line, SearchValues<char>? separators)
        {
            if (separators == null)
            {
                var fieldCount = 0;
                var offset = 0;
                while (offset < line.Length)
                {
                    while (offset < line.Length && line[offset] is ' ' or '\t')
                        offset++;
                    if (offset >= line.Length)
                        break;

                    fieldCount++;
                    while (offset < line.Length && line[offset] is not (' ' or '\t'))
                        offset++;
                }

                if (fieldCount == 0)
                    return [];

                var fields = AllocateFields(fieldCount);
                offset = 0;
                var fieldIndex = 0;
                while (offset < line.Length)
                {
                    while (offset < line.Length && line[offset] is ' ' or '\t')
                        offset++;
                    if (offset >= line.Length)
                        break;

                    var end = offset;
                    while (end < line.Length && line[end] is not (' ' or '\t'))
                        end++;
                    var length = end - offset;
                    fields[fieldIndex++] = new ColumnField(
                        offset,
                        length,
                        GetTextWidth(line.AsSpan(offset, length)));
                    offset = end;
                }

                return fields;
            }

            var explicitFieldCount = 1;
            foreach (var value in line)
            {
                if (separators.Contains(value))
                    explicitFieldCount++;
            }

            var explicitFields = AllocateFields(explicitFieldCount);
            var start = 0;
            var explicitFieldIndex = 0;
            for (var index = 0; index <= line.Length; index++)
            {
                if (index < line.Length && !separators.Contains(line[index]))
                    continue;

                var length = index - start;
                explicitFields[explicitFieldIndex++] = new ColumnField(
                    start,
                    length,
                    GetTextWidth(line.AsSpan(start, length)));
                start = index + 1;
            }

            return explicitFields;

            ColumnField[] AllocateFields(int count)
            {
                // Preflight the field array and subsequent width-list growth together,
                // before allocating or populating a row that cannot fit.
                var addedWidths = Math.Max(0, count - widths.Count);
                ReserveMemory(ArrayHeaderBytes + (long)FieldMemoryBytes * count
                    + (long)WidthMemoryBytes * addedWidths);
                return new ColumnField[count];
            }
        }

        void ReserveMemory(long bytes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            memory.Grow(bytes);
        }

        static int GetTextWidth(ReadOnlySpan<char> value) => value.Length;

    }

    private readonly record struct ColumnValue(string Text, int TextWidth);

    private readonly record struct ColumnField(int Start, int Length, int TextWidth);

    private readonly record struct ColumnRow(string Text, IReadOnlyList<ColumnField> Fields);

    private readonly record struct InputProcessingResult(ByteReadResult Read, InputRejection Rejection);

    private enum InputRejection { None, InvalidUtf8, MemoryLimitExceeded }
}
