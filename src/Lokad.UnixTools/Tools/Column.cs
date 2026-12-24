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

    [Argument("Fill the available table width, including trailing spaces.", Short = 'm', Long = "table-maxout", AllowRepeated = true)]
    public bool MaxOut { get; init; }

    [Argument("Color policy for unstyled cells (auto, never or always).", Long = "color")]
    public IReadOnlyList<OptionalValue<string>> ColorModes { get; init; } = [];

    [Argument("Keep empty input lines.", Short = 'L', Long = "keep-empty-lines", AllowRepeated = true)]
    public bool KeepEmptyLines { get; init; }

    [Argument("Characters separating table fields.", Short = 's', LongNames = new[] { "separator", "input-separator" }, ConsumeNextValueVerbatim = true)]
    public string? Separator { get; init; }

    [Argument("String separating output table columns.", Short = 'o', Long = "output-separator", ConsumeNextValueVerbatim = true)]
    public string? OutputSeparator { get; init; }

    [Argument("Fill rows before columns.", Short = 'x', Long = "fillrows", AllowRepeated = true)]
    public bool FillRows { get; init; }

    [Argument("Output width in columns (default 80). Zero or unlimited disables wrapping.",
        Short = 'c', Long = "output-width", ConsumeNextValueVerbatim = true)]
    public string[] OutputWidths { get; init; } = [];

    [Argument("Pad non-table columns with at least this many spaces instead of tabs.",
        Short = 'S', Long = "use-spaces", ConsumeNextValueVerbatim = true)]
    public string[] Spacings { get; init; } = [];

    [Argument("Use the first input row as column names.", Short = 'K', Long = "table-header-as-columns", AllowRepeated = true)]
    public bool HeaderAsColumns { get; init; }

    [Argument("Define one column with name=NAME, right, hidden, wrap, trunc or noextremes.", Short = 'C', Long = "table-column", ConsumeNextValueVerbatim = true)]
    public string[] Definitions { get; init; } = [];

    [Argument("Comma-separated table headings.", Short = 'N', Long = "table-columns", ConsumeNextValueVerbatim = true)]
    public string? Names { get; init; }

    [Argument("Show tree branches in this column.", Short = 'r', Long = "tree", ConsumeNextValueVerbatim = true)]
    public string? Tree { get; init; }

    [Argument("Use this column as the row identifier.", Short = 'i', Long = "tree-id", ConsumeNextValueVerbatim = true)]
    public string? TreeId { get; init; }

    [Argument("Use this column as the parent identifier.", Short = 'p', Long = "tree-parent", ConsumeNextValueVerbatim = true)]
    public string? TreeParent { get; init; }

    [Argument("Hide selected columns.", Short = 'H', Long = "table-hide", ConsumeNextValueVerbatim = true)]
    public string? Hide { get; init; }

    [Argument("Right-align selected columns.", Short = 'R', Long = "table-right", ConsumeNextValueVerbatim = true)]
    public string? Right { get; init; }

    [Argument("Keep long cells intact and continue following columns on the next line.",
        Short = 'E', Long = "table-noextreme", ConsumeNextValueVerbatim = true)]
    public string? NoExtreme { get; init; }

    [Argument("Truncate selected table columns to fit.", Short = 'T', Long = "table-truncate", ConsumeNextValueVerbatim = true)]
    public string? Truncate { get; init; }

    [Argument("Wrap selected table columns to fit.", Short = 'W', Long = "table-wrap", ConsumeNextValueVerbatim = true)]
    public string? Wrap { get; init; }

    [Argument("Break wrapped columns at this literal separator.", Long = "wrap-separator", ConsumeNextValueVerbatim = true)]
    public string? WrapSeparator { get; init; }

    [Argument("Display selected columns first.", Short = 'O', Long = "table-order", ConsumeNextValueVerbatim = true)]
    public string? Order { get; init; }

    [Argument("Keep the remainder of each row in the last column.", Short = 'l', Long = "table-columns-limit", ConsumeNextValueVerbatim = true)]
    public string[] Limits { get; init; } = [];

    [Argument("Suppress column headings.", Short = 'd', Long = "table-noheadings", AllowRepeated = true)]
    public bool NoHeadings { get; init; }

    [Argument("Output JSON using the supplied headings.", Short = 'J', Long = "json", AllowRepeated = true)]
    public bool Json { get; init; }

    [Argument("JSON table name.", Short = 'n', Long = "table-name", ConsumeNextValueVerbatim = true)]
    public string? TableName { get; init; }

    [Argument("Input files; use - for standard input.", Name = "file")]
    public RawShellPath[] Files { get; init; } = [];
}

/// <summary>Formats UTF-8 records into deterministic columns or an aligned table.</summary>
/// <remarks>
/// Rows are retained once because both layouts require widths before rendering. Fields cache their
/// widths, and rendering reuses one UTF-8 buffer. A conservative reservation from the shared governor spans
/// all input files, covering reader buffers, decoded text, rows, fields and collection growth.
/// Exhausting it stops the command before rendering. Rendering work follows output size, including padding.
/// Alignment measures Unicode display cells using the same UTF-8 profile as ls.
/// </remarks>
public sealed partial class Column : IShellTool
{
    private const int DefaultOutputWidth = 80;
    private const int TabWidth = 8;
    // Includes the 64 KiB output buffer and fixed bookkeeping.
    private const int FixedWorkspaceBytes = 128 * 1024;
    private const int ArrayHeaderBytes = 32;
    // The row structs fit in 24 bytes. Allow for string headers, all old/new list arrays
    // during geometric growth, their headers, and the initial four-element capacity.
    private const int RetainedRowOverheadBytes = 128;
    private const int FieldMemoryBytes = 3 * sizeof(int);
    // Covers the initial four-int array plus its header, and subsequent geometric growth.
    private const int WidthMemoryBytes = 48;
    private static readonly ReadOnlyMemory<byte> StandardInputDisplay = "standard input"u8.ToArray();
    private readonly IReadOnlyList<TextInputOperand> _inputs;
    private readonly SearchValues<char>? _separators;
    private readonly string _outputSeparator;
    private readonly ColumnArgs _args;
    private readonly int _limit;
    private readonly int _outputWidth;
    private readonly uint? _spacing;
    private readonly FileDescriptor _stdIn;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;

    private Column(
        IReadOnlyList<TextInputOperand> inputs,
        ColumnArgs args,
        int limit,
        int outputWidth,
        uint? spacing,
        CommandInvocation invocation)
    {
        _inputs = inputs;
        _separators = args.Table && args.Separator != null ? SearchValues.Create(args.Separator) : null;
        _outputSeparator = args.OutputSeparator ?? "  ";
        _args = args;
        _limit = limit;
        _outputWidth = outputWidth;
        _spacing = spacing;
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

        if (invocation.Arguments.Count == 1 && invocation.Arguments[0].Bytes.Span.SequenceEqual("--help"u8))
            return new TextToolHelp(Utf8Text.Encode("""
                Usage: column [OPTION]... [FILE]...
                  -t, --table             align fields in a table
                  -s, --separator CHARS   separate input fields on these characters
                  -o, --output-separator TEXT separate output fields with TEXT
                  -N, --table-columns LIST set comma-separated headings
                  -K, --table-header-as-columns use the first row as headings
                  -H, --table-hide LIST   hide columns
                  -O, --table-order LIST  display columns first
                  -R, --table-right LIST  align columns on the right
                  -r, --tree COLUMN       draw branches in this column (implies -t)
                  -i, --tree-id COLUMN    identify rows by this column
                  -p, --tree-parent COLUMN look up parents by this column
                  -J, --json              output a JSON table
                  -c, --output-width N    set layout width
                  -x, --fillrows          fill across instead of down
                Tree selectors use original column names or 1-based positions.
                """), invocation.StdOut, failureExitCode: 1);

        ColumnArgs args;
        try
        {
            if (!TextToolIO.TryGetUnixArguments(invocation,
                [('s', "separator"), ('o', "output-separator"), ('c', "output-width"), ('N', "table-columns"),
                 ('S', "use-spaces"), ('C', "table-column"), (null, "input-separator"),
                 ('W', "table-wrap"), ('T', "table-truncate"), ('E', "table-noextreme"), (null, "wrap-separator"),
                 ('r', "tree"), ('i', "tree-id"), ('p', "tree-parent"),
                 ('H', "table-hide"), ('R', "table-right"), ('O', "table-order"),
                 ('l', "table-columns-limit"), ('n', "table-name")],
                out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            args = Parser.Parse<ColumnArgs>(textArguments);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"column: {ex.Message}\n"), invocation, 1);
        }

        foreach (var color in args.ColorModes)
            if (color.TryGetValue(out var mode) && mode is not ("never" or "auto" or "always"))
                return new Error(Utf8Text.Encode($"column: unsupported color mode: {mode}\n"), invocation, 1);
        var definitions = args.Definitions.Length > 0;
        if (args.HeaderAsColumns && (definitions || args.Names != null) || definitions && args.Names != null)
            return new Error("column: -K, -C and -N cannot be combined\n"u8.ToArray(), invocation, 1);
        if (args.Json && !args.HeaderAsColumns && !definitions && string.IsNullOrEmpty(args.Names))
            return new Error("column: option --table-columns or --table-column required for --json\n"u8.ToArray(), invocation, 1);
        if (args.Tree != null && (args.TreeParent == null || args.TreeId == null))
            return new Error("column: options --tree-id and --tree-parent are required for tree formatting\n"u8.ToArray(), invocation, 1);
        if (args.Json || args.HeaderAsColumns || args.Tree != null)
            args = args with { Table = true };
        if (!args.Table && (definitions || args.Names != null || args.Hide != null || args.Right != null
            || args.Order != null || args.Wrap != null || args.Truncate != null || args.NoExtreme != null))
            return new Error("column: option --table required for all --table-*\n"u8.ToArray(), invocation, 1);
        if (args.WrapSeparator is "")
            return new Error("column: wrap separator cannot be empty\n"u8.ToArray(), invocation, 1);
        var limit = int.MaxValue;
        foreach (var requested in args.Limits)
            if (!int.TryParse(requested, NumberStyles.None, CultureInfo.InvariantCulture, out limit) || limit == 0)
                return new Error("column: columns limit must be greater than zero\n"u8.ToArray(), invocation, 1);

        if (args.Table && args.FillRows)
            return new Error(Utf8Text.Encode("column: options --fillrows and --table cannot be combined\n"), invocation, 1);
        var width = DefaultOutputWidth;
        foreach (var requested in args.OutputWidths)
        {
            if (requested == "unlimited")
                width = 0;
            else if (!int.TryParse(requested, NumberStyles.None, CultureInfo.InvariantCulture, out width))
                return new Error(Utf8Text.Encode($"column: invalid columns argument: '{requested}'\n"), invocation, 1);
        }

        uint? spacing = null;
        foreach (var requested in args.Spacings)
        {
            if (!uint.TryParse(requested, NumberStyles.AllowLeadingSign | NumberStyles.AllowLeadingWhite,
                    CultureInfo.InvariantCulture, out var spaces))
                return new Error(Utf8Text.Encode($"column: invalid spaces argument: '{requested}'\n"), invocation, 1);
            spacing = spaces;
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

        return new Column(inputs, args, limit, width, spacing, invocation);
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        using var memory = new MemoryCapacity(host.MemoryBudget, FixedWorkspaceBytes);
        ColumnRow? heading = null;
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
                failed = result.Read.IsError || result.MemoryLimitExceeded;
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
            if (result.MemoryLimitExceeded)
            {
                await ReportErrorAsync("column: shared memory budget exhausted\n"u8.ToArray())
                    .ConfigureAwait(false);
                return 1;
            }

            if (result.Read.Error is { } detail)
            {
                await ReportErrorAsync(ShellToolErrors.FormatReadError("column", inputDisplay, detail))
                    .ConfigureAwait(false);
            }
        }

        if (!diagnostics.CanWriteTo(_stdOut))
            return 1;

        var rendered = _args.Table
            ? await RenderTableAsync(tableRows, heading, widths, output, diagnostics, memory, cancellationToken).ConfigureAwait(false)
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
                    // util-linux treats each input line as a NUL-terminated string.
                    var nul = bytes.Span.IndexOf((byte)0);
                    if (nul >= 0)
                        bytes = bytes[..nul];
                    // Drop whitespace-only records before charging retained rows. Interior CR is data.
                    if (bytes.Span.Trim(" \t\v\f\r"u8).IsEmpty)
                    {
                        if (!_args.KeepEmptyLines)
                            continue;
                        bytes = ReadOnlyMemory<byte>.Empty;
                    }
                    var line = DecodeRow(bytes);
                    if (_args.Table)
                    {
                        var fields = SplitFields(line, _separators);
                        if (_args.HeaderAsColumns && heading == null)
                        {
                            heading = new ColumnRow(line, fields);
                            continue;
                        }
                        while (widths.Count < fields.Count)
                            widths.Add(0);
                        for (var index = 0; index < fields.Count; index++)
                            widths[index] = Math.Max(widths[index], fields[index].TextWidth);

                        tableRows.Add(new ColumnRow(line, fields));
                    }
                    else
                    {
                        columnValues.Add(new ColumnValue(line, TextDisplayWidth.Measure(line)));
                    }
                }
            }
            catch (MemoryBudgetExceededException)
            {
                return new InputProcessingResult(reader.ReadFailure, MemoryLimitExceeded: true);
            }

            return new InputProcessingResult(reader.ReadFailure, MemoryLimitExceeded: false);
        }

        string DecodeRow(ReadOnlyMemory<byte> bytes)
        {
            if (System.Text.Unicode.Utf8.IsValid(bytes.Span))
            {
                ReserveMemory(RetainedRowOverheadBytes + (long)sizeof(char) * bytes.Length);
                return Utf8Text.Decode(bytes);
            }

            // Escape each bad byte individually, including truncated sequences.
            // Count first to admit the expanded row without a second buffer.
            var length = DecodeEscaped(bytes.Span, Span<char>.Empty, cancellationToken);
            ReserveMemory(RetainedRowOverheadBytes + sizeof(char) * length);
            if (length > Array.MaxLength / sizeof(char))
                throw new MemoryBudgetExceededException();
            return string.Create((int)length, (bytes, cancellationToken), static (destination, state) =>
                DecodeEscaped(state.bytes.Span, destination, state.cancellationToken));

            static long DecodeEscaped(ReadOnlySpan<byte> source, Span<char> destination, CancellationToken token)
            {
                const string hex = "0123456789abcdef";
                var length = 0L;
                var count = 0;
                while (!source.IsEmpty)
                {
                    if ((count++ & 4095) == 0)
                        token.ThrowIfCancellationRequested();
                    if (Rune.DecodeFromUtf8(source, out var rune, out var size) == OperationStatus.Done)
                    {
                        if (!destination.IsEmpty)
                            rune.EncodeToUtf16(destination[(int)length..]);
                        length += rune.Utf16SequenceLength;
                        source = source[size..];
                    }
                    else
                    {
                        if (!destination.IsEmpty)
                        {
                            var at = (int)length;
                            destination[at] = '\\';
                            destination[at + 1] = 'x';
                            destination[at + 2] = hex[source[0] >> 4];
                            destination[at + 3] = hex[source[0] & 15];
                        }
                        length += 4;
                        source = source[1..];
                    }
                }
                return length;
            }
        }

        async Task<bool> RenderColumnsAsync()
        {
            if (columnValues.Count == 0)
                return true;

            var maximumWidth = 0;
            foreach (var value in columnValues)
                maximumWidth = Math.Max(maximumWidth, value.TextWidth);

            // Tab mode reserves whole tab stops. With spaces the final column needs no gap.
            var tabs = maximumWidth / TabWidth + 1;
            var capacity = _spacing is { } gap
                ? ((long)_outputWidth + gap) / Math.Max(1L, (long)maximumWidth + gap)
                : _outputWidth / TabWidth / tabs;
            var columnCount = (int)Math.Clamp(capacity, 1, columnValues.Count);
            var rowCount = 1 + (columnValues.Count - 1) / columnCount;
            var step = _args.FillRows ? 1 : rowCount;
            for (var rowIndex = 0; rowIndex < rowCount; rowIndex++)
            {
                for (var columnIndex = 0; columnIndex < columnCount; columnIndex++)
                {
                    var valueIndex = _args.FillRows
                        ? rowIndex * columnCount + columnIndex
                        : rowIndex + columnIndex * rowCount;
                    if (valueIndex >= columnValues.Count)
                        break;

                    var value = columnValues[valueIndex];
                    await output.WriteUtf8Async(value.Text.AsMemory()).ConfigureAwait(false);
                    if (columnIndex + 1 < columnCount && valueIndex + step < columnValues.Count)
                    {
                        // Two columns fit, so the gap plus maximum width fits an int.
                        if (_spacing is { } spaces)
                            await output.WriteRepeatedByteAsync((byte)' ', maximumWidth - value.TextWidth + (int)spaces)
                                .ConfigureAwait(false);
                        else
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
            // Make the same bounded scan twice so the final array is admitted before allocation.
            var count = Scan(null);
            if (count == 0)
                return [];
            var addedWidths = Math.Max(0, count - widths.Count);
            ReserveMemory(ArrayHeaderBytes + (long)FieldMemoryBytes * count
                + (long)WidthMemoryBytes * addedWidths);
            var fields = new ColumnField[count];
            Scan(fields);
            return fields;

            int Scan(ColumnField[]? destination)
            {
                var index = 0;
                var start = 0;
                while (start <= line.Length)
                {
                    if (separators == null)
                    {
                        while (start < line.Length && line[start] is ' ' or '\t')
                            start++;
                        if (start == line.Length)
                            break;
                    }
                    var end = -1;
                    if (index + 1 < _limit)
                    {
                        var tail = line.AsSpan(start);
                        end = separators == null ? tail.IndexOfAny(' ', '\t') : tail.IndexOfAny(separators);
                    }
                    var length = end < 0 ? line.Length - start : end;
                    if (destination != null)
                        destination[index] = new ColumnField(start, length, TextDisplayWidth.Measure(line.AsSpan(start, length)));
                    index++;
                    if (end < 0)
                        break;
                    start += length + 1;
                }
                return index;
            }
        }

        void ReserveMemory(long bytes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            memory.Grow(bytes);
        }


    }

    private readonly record struct ColumnValue(string Text, int TextWidth);

    private readonly record struct ColumnField(int Start, int Length, int TextWidth);

    private readonly record struct ColumnRow(string Text, IReadOnlyList<ColumnField> Fields)
    {
        public TreeCell? Branch { get; init; }

        public int Width(int index) => Branch is { } branch && branch.Index == index ? branch.Width
            : index < Fields.Count ? Fields[index].TextWidth : 0;
    }

    private readonly record struct InputProcessingResult(ByteReadResult Read, bool MemoryLimitExceeded);
}
