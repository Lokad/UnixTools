using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

/// <summary>Sorts records with deterministic comparisons, key selection and bounded input memory.</summary>
public sealed partial class Sort : IShellTool
{
    private static readonly ShellValue[] LongNames = TextToolIO.ByteOptionNames(
        "batch-size", "buffer-size", "check", "compress-program", "debug", "dictionary-order", "field-separator",
        "files0-from", "general-numeric-sort", "help", "human-numeric-sort", "ignore-case",
        "ignore-leading-blanks", "ignore-nonprinting", "key", "merge", "month-sort", "numeric-sort", "output",
        "parallel", "random-sort", "random-source", "reverse", "sort", "stable", "temporary-directory", "unique",
        "version", "version-sort", "zero-terminated");

    private static readonly ReadOnlyMemory<byte> HelpMessage = Utf8Text.Encode("""
        Usage: sort [OPTION]... [FILE]...
        Sort lines of text.

          -b, --ignore-leading-blanks     ignore leading blanks
          -c, --check[=diagnose-first]    report the first record out of order
          -C, --check=quiet               check order without reporting disorder
          -d, --dictionary-order          consider only blanks and alphanumerics
          -f, --ignore-case               fold lower case to upper case characters
          -g, --general-numeric-sort      compare according to general numeric value
          -h, --human-numeric-sort        compare according to human-readable numeric value
          -i, --ignore-nonprinting        consider only printable characters
          -m, --merge                     merge presorted inputs without reordering each input
          -M, --month-sort                compare month names
          -n, --numeric-sort              compare according to leading numeric value
          -o, --output=FILE               write to FILE after successful input
          -r, --reverse                   reverse the result of comparisons
          -s, --stable                    preserve input order for equal keys
          -u, --unique                    output only the first record with equal keys
          -V, --version-sort              natural sort of version numbers within text
          -z, --zero-terminated           end records with NUL, not newline
          -t, --field-separator=SEP       use SEP as the field separator
          +POS1 [-POS2]                   zero-based start and exclusive end of a historical key
          -k, --key=KEY                   sort by FIELD[.BYTE][,FIELD[.BYTE]] in priority order
              --parallel=N                accept a positive worker limit (execution is serial)
              --sort=WORD                 numeric, general-numeric, human-numeric, month or version
              --files0-from=FILE          read NUL-terminated input names from FILE, or - for stdin
              --help                      display this help and exit

        Key suffixes bdfghiMnrV override global ordering options for that key.
        General numeric (-g) uses 64 significant bits and extended range, with overflow to infinity and underflow to zero.
        Random sort (-R) is not supported because Lokad.UnixTools execution is deterministic.
        """);
    private enum SortMode { Order, Merge, Check, CheckQuiet }

    private readonly SortMode _mode;
    private readonly ResolvedPath? _output;
    private readonly TextInputOperand? _filesFrom;
    private readonly ShellPath _currentDirectory;
    private readonly IReadOnlyList<TextInputOperand> _paths;
    private readonly FileDescriptor _stdIn;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;
    /// <summary>Gets whether records with equal selected keys are emitted only once.</summary>
    private readonly bool _unique;
    /// <summary>Gets whether records end with NUL instead of LF.</summary>
    private readonly bool _zeroTerminated;
    private readonly bool _stable;
    /// <summary> Gets the selected fields and comparison options in priority order. </summary>
    private readonly IReadOnlyList<SortKey> _keys;
    /// <summary> Gets whether whole-line tie-breakers are reversed. </summary>
    private readonly bool _reverse;
    /// <summary> Gets the field separator for key extraction. </summary>
    private readonly FieldSeparator _separator;

    private Sort(
        IReadOnlyList<TextInputOperand> paths,
        CommandInvocation invocation,
        SortMode mode,
        ResolvedPath? output,
        TextInputOperand? filesFrom,
        bool unique,
        bool stable,
        bool zeroTerminated,
        IReadOnlyList<SortKey> keys,
        bool reverse,
        FieldSeparator separator)
    {
        _paths = paths;
        _mode = mode;
        _output = output;
        _filesFrom = filesFrom;
        _currentDirectory = invocation.CurrentDirectory;
        _stdIn = invocation.StdIn;
        _stdOut = invocation.StdOut;
        _stdErr = invocation.StdErr;
        _unique = unique;
        _stable = stable;
        _zeroTerminated = zeroTerminated;
        _keys = keys;
        _reverse = reverse;
        _separator = separator;
    }

    /// <summary>
    ///     If the provided command invocation is a 'sort' call, parse and return it,
    ///     otherwise return null.
    /// </summary>
    /// <remarks>
    ///     If the invocation is a 'sort' call but the arguments are invalid or the
    ///     parsing fails, returns a tool that emits its errors on stderr and exits 2.
    /// </remarks>
    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (invocation.CommandName != "sort" && !invocation.CommandName.EndsWith("/sort"))
        {
            return null;
        }

        var globalComparison = OrderFlags.None;
        var separator = new FieldSeparator(IsCustom: false, Value: 0);

        var mode = SortMode.Order;
        ResolvedPath? output = null;
        TextInputOperand? filesFrom = null;
        var unique = false;
        var stable = false;
        var zeroTerminated = false;
        var specifications = new List<KeySpecification>();
        var files = new List<RawShellPath>();
        var parser = new CommandLineOptionParser(invocation.Arguments, allowSingleDashLongOptions: false);
        while (parser.TryRead(out var item))
        {
            TextToolIO.ExpandLongOption(ref item, LongNames);
            if (item.Kind == CommandLineOptionKind.LongOption && !item.HasValue && item.LongName.Bytes.Span.SequenceEqual("help"u8))
                return new TextToolHelp(HelpMessage, invocation.StdOut, failureExitCode: 2);
            if (item.Kind == CommandLineOptionKind.Argument)
            {
                if (!invocation.TryDecodeArgument(item.ArgumentValue, out var pathText, out var decodeError))
                    return new Error(decodeError, invocation, 2);
                // A failed +POS match is an ordinary path. Only an immediately
                // following -DIGIT word can supply the exclusive end.
                if (parser.ParsingOptions && pathText.StartsWith('+')
                    && TryParseKeyField(pathText.AsSpan(1), true, true, out var start, out var modifiers)
                    && IsHistoricalSuffix(modifiers))
                {
                    var flags = OrderFlags.None;
                    if (!TryApplyKeyModifiers(pathText, start.Field, modifiers, ref flags, out var error))
                        return new Error(Utf8Text.Encode(error), invocation, 2);
                    KeyPosition? end = null;
                    if (parser.ArgumentsConsumed < invocation.Arguments.Count
                        && invocation.Arguments[parser.ArgumentsConsumed].Bytes.Span is [(byte)'-', >= (byte)'0' and <= (byte)'9', ..])
                    {
                        parser.TryReadRaw(out var endValue);
                        if (!invocation.TryDecodeArgument(endValue, out var endText, out decodeError))
                            return new Error(decodeError, invocation, 2);
                        if (!TryParseKeyField(endText.AsSpan(1), false, true, out var limit, out var suffix)
                            || !IsHistoricalSuffix(suffix))
                            return new Error("sort: invalid key\n"u8.ToArray(), invocation, 2);
                        if (!TryApplyKeyModifiers(endText, start.Field, suffix, ref flags, out error))
                            return new Error(Utf8Text.Encode(error), invocation, 2);
                        end = limit;
                    }
                    specifications.Add(new KeySpecification(start, end, flags));
                    continue;
                }
                if (!RawShellPath.TryParse(pathText, out var path))
                {
                    return new Error(ByteMemoryBuilder.CreateUnaccounted(0).Append("sort: invalid value `"u8)
                        .Append(item.ArgumentValue.Bytes).Append("`\n"u8).ToMemory(), invocation, 2);
                }

                files.Add(path);
                continue;
            }

            if (item.Kind == CommandLineOptionKind.LongOption && item.LongName.Bytes.Span.SequenceEqual("parallel"u8))
            {
                var value = item.Value;
                if (!item.HasValue && !parser.TryReadRaw(out value))
                    return OptionError("option "u8, item, " requires an argument\n"u8);
                // GNU accepts even limits beyond size_t. We never start extra workers.
                var digits = value.Bytes.Span.TrimStart(" \t\r\n\v\f"u8);
                if (digits.StartsWith("+"u8))
                    digits = digits[1..];
                if (digits.IsEmpty || digits.IndexOfAnyExceptInRange((byte)'0', (byte)'9') >= 0)
                    return new Error("sort: invalid --parallel argument\n"u8.ToArray(), invocation, 2);
                if (digits.IndexOfAnyExcept((byte)'0') < 0)
                    return new Error("sort: number in parallel must be nonzero\n"u8.ToArray(), invocation, 2);
                continue;
            }

            if (item.Kind == CommandLineOptionKind.LongOption && item.LongName.Bytes.Span.SequenceEqual("sort"u8))
            {
                var value = item.Value;
                if (!item.HasValue && !parser.TryReadRaw(out value))
                    return OptionError("option "u8, item, " requires an argument\n"u8);
                var word = value.Bytes.Span;
                // The supported modes have distinct initials, so every nonempty
                // prefix is unambiguous. Validate even modes superseded by a key.
                if (!word.IsEmpty && "random"u8.StartsWith(word))
                    return RandomSortError();
                var modeFlag = word.IsEmpty ? OrderFlags.None
                    : "numeric"u8.StartsWith(word) ? OrderFlags.Numeric
                    : "general-numeric"u8.StartsWith(word) ? OrderFlags.GeneralNumeric
                    : "human-numeric"u8.StartsWith(word) ? OrderFlags.HumanNumeric
                    : "month"u8.StartsWith(word) ? OrderFlags.Month
                    : "version"u8.StartsWith(word) ? OrderFlags.Version
                    : OrderFlags.None;
                if (modeFlag == OrderFlags.None)
                {
                    var message = ByteMemoryBuilder.CreateUnaccounted(0).Append("sort: invalid argument '"u8)
                        .Append(value.Bytes).Append("' for '--sort'\n"u8);
                    return new Error(message.ToMemory(), invocation, 1);
                }
                globalComparison |= modeFlag;
                continue;
            }

            var listOption = item.Kind == CommandLineOptionKind.LongOption && item.LongName.Bytes.Span.SequenceEqual("files0-from"u8);
            var option = item.Kind == CommandLineOptionKind.ShortOption
                ? item.ShortName
                : GetLongOption(item.LongName.Bytes.Span);
            if (item.Kind == CommandLineOptionKind.LongOption && option == 0 && !listOption)
                return OptionError("unknown option "u8, item, "\n"u8);

            if (option is (byte)'c' or (byte)'C')
            {
                var requested = option == (byte)'c' ? SortMode.Check : SortMode.CheckQuiet;
                if (item.HasValue)
                {
                    var value = item.Value.Bytes.Span;
                    if (value.IsEmpty)
                        return new Error("sort: invalid check mode\n"u8.ToArray(), invocation, 1);
                    if ("quiet"u8.StartsWith(value) || "silent"u8.StartsWith(value))
                        requested = SortMode.CheckQuiet;
                    else if (!"diagnose-first"u8.StartsWith(value))
                        return new Error("sort: invalid check mode\n"u8.ToArray(), invocation, 1);
                }
                if (mode is SortMode.Check or SortMode.CheckQuiet && mode != requested)
                    return new Error("sort: options '-cC' are incompatible\n"u8.ToArray(), invocation, 2);
                mode = requested;
                continue;
            }

            if (listOption || option is (byte)'t' or (byte)'k' or (byte)'o')
            {
                var value = item.Value;
                if (!item.HasValue
                    && !(item.Kind == CommandLineOptionKind.ShortOption && parser.TryReadShortGroupRemainder(out value))
                    && !parser.TryReadRaw(out value))
                {
                    return OptionError("option "u8, item, " expects a value\n"u8);
                }

                if (listOption || option == (byte)'o')
                {
                    if (!invocation.TryDecodeArgument(value, out var raw, out var decodeError))
                        return new Error(decodeError, invocation, 2);
                    if (!PathResolution.TryResolveReadArgument(raw, invocation.CurrentDirectory, out var path))
                        return new Error("sort: invalid file name\n"u8.ToArray(), invocation, 2);
                    if (listOption)
                    {
                        filesFrom = raw == "-" ? TextInputOperand.StandardInput : new TextInputOperand(path);
                        continue;
                    }
                    if (output is { } previous && !previous.Display.Span.SequenceEqual(path.Display.Span))
                        return new Error("sort: multiple output files specified\n"u8.ToArray(), invocation, 2);
                    output = path;
                    continue;
                }

                if (option == (byte)'k')
                {
                    if (!invocation.TryDecodeArgument(value, out var keyText, out var decodeError))
                        return new Error(decodeError, invocation, 2);
                    if (!TryParseKey(keyText, out var key, out var error))
                        return new Error(Utf8Text.Encode(error), invocation, 2);
                    specifications.Add(key);
                    continue;
                }

                if (value.IsEmpty)
                    return new Error("sort: empty tab\n"u8.ToArray(), invocation, 2);

                // Only \0 is a sort option escape; shell quoting is already expanded.
                var bytes = value.Bytes.Span;
                var isBackslashZero = bytes.SequenceEqual("\\0"u8);
                if (bytes.Length != 1 && !isBackslashZero)
                {
                    return new Error(FormatSeparatorError(value.Bytes), invocation, 2);
                }

                var selected = isBackslashZero ? (byte)0 : bytes[0];
                if (separator.IsCustom && separator.Value != selected)
                    return new Error("sort: incompatible tabs\n"u8.ToArray(), invocation, 2);

                separator = new FieldSeparator(IsCustom: true, Value: selected);
                continue;
            }

            if (item.HasValue)
                return OptionError("unexpected option "u8, item, "\n"u8);

            var flag = OrderFlag((char)option);
            if (flag != OrderFlags.None)
            {
                globalComparison |= flag;
                continue;
            }

            switch (option)
            {
                case (byte)'m':
                    if (mode == SortMode.Order)
                        mode = SortMode.Merge;
                    break;
                case (byte)'s': stable = true; break;
                case (byte)'u': unique = true; break;
                case (byte)'z': zeroTerminated = true; break;
                case (byte)'R':
                    return RandomSortError();
                default:
                    return OptionError("unknown short option "u8, item, "\n"u8);
            }
        }

        var keys = new List<SortKey>(specifications.Count);
        foreach (var (start, end, modifiers) in specifications)
        {
            // GNU sort inherits global options only when neither position has modifiers.
            var flags = modifiers == OrderFlags.None ? globalComparison : modifiers;
            if (!ComparisonOptions.TryCreate(flags & ~OrderFlags.IgnoreLeadingBlanks, out var comparison))
                return new Error("sort: incompatible ordering options\n"u8.ToArray(), invocation, 2);
            var blanks = modifiers == OrderFlags.None && (flags & OrderFlags.IgnoreLeadingBlanks) != 0;
            keys.Add(new SortKey(blanks ? start with { SkipBlanks = true } : start,
                blanks && end is { } limit ? limit with { SkipBlanks = true } : end, comparison));
        }
        if (keys.Count == 0)
        {
            if (!ComparisonOptions.TryCreate(globalComparison, out var comparison))
                return new Error("sort: incompatible ordering options\n"u8.ToArray(), invocation, 2);
            keys.Add(new SortKey(default, null, comparison));
        }

        if (filesFrom.HasValue && files.Count != 0)
            return new Error("sort: file operands cannot be combined with --files0-from\n"u8.ToArray(), invocation, 2);
        if (mode is SortMode.Check or SortMode.CheckQuiet && (files.Count > 1 || output.HasValue))
            return new Error("sort: checking requires one input and no output file\n"u8.ToArray(), invocation, 2);
        var paths = TextToolIO.ResolveOperands(files, invocation.CurrentDirectory);
        return new Sort(
            paths, invocation, mode, output, filesFrom, unique, stable, zeroTerminated,
            keys, (globalComparison & OrderFlags.Reverse) != 0, separator);

        Error RandomSortError() =>
            new("sort: random sort (-R) is not supported because Lokad.UnixTools execution is deterministic.\n"u8.ToArray(), invocation, 2);

        Error OptionError(ReadOnlySpan<byte> prefix, CommandLineOptionItem item, ReadOnlySpan<byte> suffix)
        {
            var message = ByteMemoryBuilder.CreateUnaccounted(0).Append("sort: "u8).Append(prefix).Append("`-"u8);
            if (item.Kind == CommandLineOptionKind.LongOption)
                message.Append((byte)'-').Append(item.LongName.Bytes);
            else
                message.Append(item.ShortName);
            return new Error(message.Append((byte)'`').Append(suffix).ToMemory(), invocation, 2);
        }

        static byte GetLongOption(ReadOnlySpan<byte> name)
        {
            if (name.SequenceEqual("merge"u8)) return (byte)'m';
            if (name.SequenceEqual("check"u8)) return (byte)'c';
            if (name.SequenceEqual("output"u8)) return (byte)'o';
            if (name.SequenceEqual("stable"u8)) return (byte)'s';
            if (name.SequenceEqual("unique"u8)) return (byte)'u';
            if (name.SequenceEqual("zero-terminated"u8)) return (byte)'z';
            if (name.SequenceEqual("ignore-leading-blanks"u8)) return (byte)'b';
            if (name.SequenceEqual("dictionary-order"u8)) return (byte)'d';
            if (name.SequenceEqual("ignore-case"u8)) return (byte)'f';
            if (name.SequenceEqual("general-numeric-sort"u8)) return (byte)'g';
            if (name.SequenceEqual("human-numeric-sort"u8)) return (byte)'h';
            if (name.SequenceEqual("ignore-nonprinting"u8)) return (byte)'i';
            if (name.SequenceEqual("month-sort"u8)) return (byte)'M';
            if (name.SequenceEqual("numeric-sort"u8)) return (byte)'n';
            if (name.SequenceEqual("reverse"u8)) return (byte)'r';
            if (name.SequenceEqual("version-sort"u8)) return (byte)'V';
            if (name.SequenceEqual("random-sort"u8)) return (byte)'R';
            if (name.SequenceEqual("field-separator"u8)) return (byte)'t';
            if (name.SequenceEqual("key"u8)) return (byte)'k';
            return 0;
        }

        static OrderFlags OrderFlag(char name) => name switch
        {
            'b' => OrderFlags.IgnoreLeadingBlanks,
            'd' => OrderFlags.DictionaryOrder,
            'f' => OrderFlags.FoldCase,
            'g' => OrderFlags.GeneralNumeric,
            'h' => OrderFlags.HumanNumeric,
            'i' => OrderFlags.IgnoreNonprinting,
            'M' => OrderFlags.Month,
            'n' => OrderFlags.Numeric,
            'r' => OrderFlags.Reverse,
            'V' => OrderFlags.Version,
            _ => OrderFlags.None
        };

        static bool IsHistoricalSuffix(ReadOnlySpan<char> suffix)
        {
            foreach (var flag in suffix)
                if (flag != 'R' && OrderFlag(flag) == OrderFlags.None)
                    return false;
            return true;
        }

        static bool TryParseKey(
            string key,
            out KeySpecification sortKey,
            out string error)
        {
            sortKey = default;
            error = string.Empty;

            var commaIndex = key.IndexOf(',');
            var startText = commaIndex < 0 ? key.AsSpan() : key.AsSpan(0, commaIndex);
            KeyPosition end = default;
            ReadOnlySpan<char> endModifiers = default;
            if (!TryParseKeyField(startText, true, false, out var start, out var startModifiers)
                || commaIndex >= 0 && !TryParseKeyField(key.AsSpan(commaIndex + 1), false, false, out end, out endModifiers))
            {
                error = "sort: invalid key\n";
                return false;
            }

            var comparison = OrderFlags.None;
            if (!TryApplyKeyModifiers(key, start.Field, startModifiers, ref comparison, out error)
                || !TryApplyKeyModifiers(key, start.Field, endModifiers, ref comparison, out error))
                return false;
            sortKey = new KeySpecification(start, commaIndex >= 0 ? end : null, comparison);
            return true;
        }

        static bool TryParseKeyField(ReadOnlySpan<char> text, bool isStart, bool historical,
            out KeyPosition position, out ReadOnlySpan<char> modifiers)
        {
            position = default;
            modifiers = default;
            if (!TryNumber(ref text, out var field) || !historical && field == 0)
                return false;
            var offset = isStart && !historical ? 1 : 0;
            if (text.StartsWith("."))
            {
                text = text[1..];
                if (!TryNumber(ref text, out offset) || isStart && !historical && offset == 0)
                    return false;
            }

            if (historical)
            {
                // -F.0 ends at the end of field F, while -F.C with C > 0
                // includes C bytes of field F+1. GNU clamps -0 to field 1.
                if ((isStart || offset != 0) && field < int.MaxValue)
                    field++;
                field = Math.Max(field, 1);
                if (isStart && offset < int.MaxValue)
                    offset++;
            }
            modifiers = text;
            position = new KeyPosition(field, offset, text.Contains('b'));
            return true;

            // Anything past the largest possible record simply selects the end.
            static bool TryNumber(ref ReadOnlySpan<char> text, out int number)
            {
                number = 0;
                var length = 0;
                while (length < text.Length && char.IsAsciiDigit(text[length]))
                {
                    number = (int)Math.Min(int.MaxValue, 10L * number + (text[length++] - '0'));
                }
                text = text[length..];
                return length > 0;
            }
        }

        static bool TryApplyKeyModifiers(
            string key,
            int keyStart,
            ReadOnlySpan<char> suffix,
            ref OrderFlags keyComparison,
            out string error)
        {
            foreach (var modifier in suffix)
            {
                var flag = OrderFlag(modifier);
                if (flag != OrderFlags.None)
                {
                    keyComparison |= flag;
                    continue;
                }
                switch (modifier)
                {
                    case 'R':
                        error = "sort: random sort key modifier 'R' is not supported because Lokad.UnixTools execution is deterministic.\n";
                        return false;
                    default:
                        error = "sort: unsupported key modifier '" + modifier + "' in -k" + key
                            + "; supported key modifiers are b, d, f, g, h, i, M, n, r, and V. Use explicit options where possible, for example 'sort -n -r -k"
                            + keyStart + "'.\n";
                        return false;
                }
            }

            error = string.Empty;
            return true;
        }

        static ReadOnlyMemory<byte> FormatSeparatorError(ReadOnlyMemory<byte> value)
        {
            var quoted = ByteMemoryBuilder.CreateUnaccounted(256).Append("sort: multi-character tab ‘"u8);
            Span<byte> escaped = stackalloc byte[4];
            while (!value.IsEmpty)
            {
                // Keep a short preview: escaping a hostile separator must not amplify its allocation.
                if (quoted.Length >= 1024)
                {
                    quoted.Append("... [truncated]"u8);
                    break;
                }
                var valid = Rune.DecodeFromUtf8(value.Span, out var rune, out var length) == OperationStatus.Done;
                if (!valid)
                    length = 1;
                var bytes = value[..length];
                value = value[length..];

                if (!valid || (rune.Value >= 0x80 && Rune.GetUnicodeCategory(rune) is
                    UnicodeCategory.Control or UnicodeCategory.LineSeparator
                    or UnicodeCategory.ParagraphSeparator or UnicodeCategory.OtherNotAssigned))
                {
                    foreach (var item in bytes.Span)
                    {
                        UnixPathFormatting.WriteOctalEscape(item, escaped);
                        quoted.Append(escaped);
                    }
                    continue;
                }

                if (rune.Value == '’')
                    quoted.Append((byte)'\\');

                // Listing escapes cover diagnostic controls, but quoted spaces stay literal.
                if (rune.Value == ' ' || rune.Value >= 0x80)
                {
                    quoted.Append(bytes);
                    continue;
                }

                var count = UnixPathFormatting.GetEscapedListingPathLength(bytes.Span);
                UnixPathFormatting.WriteEscapedListingPath(bytes.Span, escaped);
                quoted.Append(escaped[..count]);
            }

            return quoted.Append("’\n"u8).ToMemory();
        }
    }

    /// <summary>A failed open aborts the sort. Stdout keeps records from partial reads. Named output requires successful inputs.</summary>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        List<KeyValuePair<ReadOnlyMemory<byte>, long>>? groups = null;
        var lines = new List<LineEntry>();
        IReadOnlyList<IntegerLine>? orderedIntegers = null;
        var integers = _mode == SortMode.Order && _keys.Count == 1 &&
            _keys[0].Comparison.Mode == ComparisonMode.Numeric ? new List<IntegerLine>() : null;
        using var memory = new MemoryCapacity(host.MemoryBudget, 0);
        var checking = _mode is SortMode.Check or SortMode.CheckQuiet;
        var paths = _paths;
        if (_filesFrom is { } source)
        {
            var names = new List<TextInputOperand>();
            var invalid = false;
            var listed = await SequentialTextInputs.ProcessAsync(host, [source], null, _stdIn, _stdOut, diagnostics,
                "sort", ReadListAsync, cancellationToken).ConfigureAwait(false);
            if (listed.ExitCode != 0 || !listed.OutputOpen || invalid)
                return 2;
            if (names.Count == 0 || checking && names.Count > 1)
            {
                await diagnostics.WriteAsync(names.Count == 0 ? "sort: no input from file list\n"
                    : "sort: checking requires one input\n", cancellationToken).ConfigureAwait(false);
                return 2;
            }
            paths = names;

            async Task<TextInputProcessingResult> ReadListAsync(SequentialTextInput list)
            {
                using var reader = new NulPathReader(host, list, _stdOut, _stdErr, _currentDirectory, diagnostics,
                    "sort", NulPathPolicy.RequireFilesAndStopOnError, cancellationToken);
                while (await reader.ReadNextAsync().ConfigureAwait(false) is { } operand)
                {
                    memory.Grow(256 + (operand.Path?.EstimateMemoryBytes(0) ?? 0));
                    names.Add(operand);
                }
                invalid = reader.HadInvalidPath;
                return new TextInputProcessingResult(reader.ReadFailure, DescriptorWriteResult.Open);
            }
        }

        var keyReader = new KeyReader(_keys, _separator, memory, cancellationToken);
        var terminator = _zeroTerminated ? (byte)'\0' : (byte)'\n';
        if (_mode == SortMode.Merge)
        {
            var status = await MergeAsync(host, paths, keyReader, terminator, lines, memory, cancellationToken)
                .ConfigureAwait(false);
            if (status != 0 || _output is not { } target)
                return status;
            return await WriteFileAsync(target).ConfigureAwait(false);
        }

        var ordinal = _mode == SortMode.Order && _keys.Count == 1 && _keys[0].Start.Field == 0 &&
            _keys[0].Comparison with { Reverse = false } == default;
        var counts = ordinal ? new Dictionary<ReadOnlyMemory<byte>, long>(ByteMemoryComparer.Instance) : null;
        var disorder = false;
        (ReadOnlyMemory<byte> Name, OperationError Error)? directoryRead = null;
        var inputs = await SequentialTextInputs.ProcessAsync(host, paths, null, _stdIn, _stdOut, diagnostics,
            "sort", checking ? CheckAsync : CollectAsync, StopOnOpenFailureAsync, cancellationToken).ConfigureAwait(false);
        // GNU checks that all inputs can open before creating the destination.
        // Ordinary sort truncates only on publication. Merge truncates earlier.
        if (inputs.OutputOpen && directoryRead is { } pending && _output is { } destination)
        {
            var failure = await TextToolIO.OpenEmptyOutputAsync(host, destination,
                FileCreationMode.CreateNew, cancellationToken).ConfigureAwait(false);
            var message = failure is null or { Kind: OperationErrorKind.AlreadyExists }
                ? ShellToolErrors.FormatPathError("sort: read failed", pending.Name, pending.Error)
                : ShellToolErrors.FormatPathError("sort", destination.Display, failure);
            await diagnostics.WriteAsync(message, cancellationToken).ConfigureAwait(false);
            return 2;
        }
        if (inputs.FirstOpenFailure != null || !inputs.OutputOpen ||
            inputs.ExitCode != 0 && (checking || _output.HasValue || _filesFrom.HasValue))
            return 2;
        if (checking)
            return disorder ? 1 : 0;

        if (counts != null)
        {
            groups = new(counts.Count);
            var ordered = true;
            foreach (var group in counts)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (ordered && groups.Count > 0 && CompareGroups(groups[^1], group) > 0)
                    ordered = false;
                groups.Add(group);
            }
            if (!ordered)
                groups.SortWithCancellation(CompareGroups, cancellationToken);

            int CompareGroups(KeyValuePair<ReadOnlyMemory<byte>, long> a, KeyValuePair<ReadOnlyMemory<byte>, long> b) =>
                _reverse ? b.Key.Span.SequenceCompareTo(a.Key.Span) : a.Key.Span.SequenceCompareTo(b.Key.Span);
        }
        else if (integers != null)
        {
            orderedIntegers = OrderIntegers(integers, cancellationToken);
            integers = null;
        }
        else
            lines.SortWithCancellation(CompareEntries, cancellationToken);
        if (_output is { } path)
            return await WriteFileAsync(path).ConfigureAwait(false);

        using var output = new ShellOutputBuffer(host, _stdOut, cancellationToken);
        await EmitAsync(output).ConfigureAwait(false);
        return inputs.ExitCode != 0 || output.Result.IsError ? 2 : 0;

        async ValueTask<bool> StopOnOpenFailureAsync(ReadOnlyMemory<byte> name, OperationError? error)
        {
            if (!checking && _output.HasValue && error is { Kind: OperationErrorKind.IsDirectory } directory)
            {
                directoryRead ??= (name, directory);
                return true;
            }
            var prefix = checking ? "sort: open failed" :
                error?.Kind == OperationErrorKind.IsDirectory ? "sort: read failed" : "sort: cannot read";
            await diagnostics.WriteAsync(ShellToolErrors.FormatPathError(prefix, name, error), cancellationToken)
                .ConfigureAwait(false);
            return false;
        }

        async Task EmitAsync(ShellOutputBuffer buffer)
        {
            if (groups != null)
            {
                foreach (var group in groups)
                {
                    for (var remaining = _unique ? 1 : group.Value; remaining > 0 && buffer.IsOpen; remaining--)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!buffer.TryWriteRecord(group.Key.Span, terminator))
                        {
                            await buffer.WriteAsync(group.Key).ConfigureAwait(false);
                            await buffer.WriteByteAsync(terminator).ConfigureAwait(false);
                        }
                    }
                    if (!buffer.IsOpen) break;
                }
            }
            if (orderedIntegers != null)
            {
                for (var i = 0; i < orderedIntegers.Count && buffer.IsOpen; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var item = orderedIntegers[i];
                    if (_unique && i > 0 && orderedIntegers[i - 1].Key == item.Key)
                        continue;
                    if (!buffer.TryWriteRecord(item.Line.Span, terminator))
                    {
                        await buffer.WriteAsync(item.Line).ConfigureAwait(false);
                        await buffer.WriteByteAsync(terminator).ConfigureAwait(false);
                    }
                }
            }
            for (var index = 0; index < lines.Count && buffer.IsOpen; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_unique && index > 0 && CompareSelectedKeys(lines[index], lines[index - 1]) == 0)
                    continue;
                await buffer.WriteAsync(lines[index].Line).ConfigureAwait(false);
                await buffer.WriteByteAsync(terminator).ConfigureAwait(false);
            }
            await buffer.FlushAsync().ConfigureAwait(false);
        }

        async Task<int> WriteFileAsync(ResolvedPath destination)
        {
            // Reserve output storage before requesting truncation, including when sorting in place.
            memory.Grow(ShellOutputBuffer.TargetBufferSize);
            var storage = new byte[ShellOutputBuffer.TargetBufferSize];
            var opened = await host.OpenWritableFileAsync(destination.Lookup, WritableFileOpenMode.WriteTruncate,
                FileCreationMode.OpenOrCreate, FileWriteRetention.AllowInMemory, cancellationToken).ConfigureAwait(false);
            if (opened.FileDescriptor is not { } descriptor)
                return await ReportAsync(opened.Error).ConfigureAwait(false);

            var failed = true;
            OperationError? closeError;
            DescriptorWriteResult result;
            try
            {
                using var buffer = new ShellOutputBuffer(host, descriptor, storage, cancellationToken);
                await EmitAsync(buffer).ConfigureAwait(false);
                result = buffer.Result;
                failed = !result.CanAcceptMore;
            }
            finally
            {
                closeError = await host.CloseOwnedDescriptorAsync(descriptor, failed).ConfigureAwait(false);
            }

            if (result.Error is { } writeError)
                return await ReportAsync(writeError).ConfigureAwait(false);
            if (closeError is { } closeFailure)
                return await ReportAsync(closeFailure).ConfigureAwait(false);
            return failed ? 2 : 0;

            async Task<int> ReportAsync(OperationError? error)
            {
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("sort", destination.Display, error),
                    cancellationToken).ConfigureAwait(false);
                return 2;
            }
        }

        async Task<TextInputProcessingResult> CollectAsync(SequentialTextInput input)
        {
            if (directoryRead != null)
                return new TextInputProcessingResult(default, DescriptorWriteResult.Open);
            // The entries retain their backing buffers across files until output.
            using var reader = new DelimitedRecordReader(host, input.Descriptor, terminator,
                DelimitedRecordStorage.Retained, memory.Grow, keepBorrow: true, cancellationToken);
            while (true)
            {
                if (!reader.TryReadBufferedRecord(out var record))
                {
                    if (await reader.ReadNextAsync().ConfigureAwait(false) is not { } next) break;
                    record = next;
                }
                if (integers != null)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (keyReader.TryInteger(record.Content.Span, out var value))
                    {
                        // Includes geometric list growth, counting offsets and a scatter buffer.
                        memory.Grow(128);
                        integers.Add(new IntegerLine(record.Content, value, integers.Count));
                        continue;
                    }
                    foreach (var item in integers)
                        lines.Add(keyReader.Create(item.Line, item.Index, memory));
                    memory.Resize(memory.Bytes - 128L * integers.Count);
                    integers = null;
                }
                if (counts == null)
                {
                    lines.Add(keyReader.Create(record.Content, lines.Count, memory));
                    continue;
                }
                // Whole-line ordinal equality makes all copies interchangeable. Keep the existing
                // per-record allowance for dictionary growth and the sorted group list.
                cancellationToken.ThrowIfCancellationRequested();
                memory.Grow(256);
                System.Runtime.InteropServices.CollectionsMarshal.GetValueRefOrAddDefault(
                    counts, record.Content, out _)++;
            }
            return new TextInputProcessingResult(reader.ReadFailure, DescriptorWriteResult.Open);
        }

        async Task<TextInputProcessingResult> CheckAsync(SequentialTextInput input)
        {
            using var retained = new MemoryCapacity(host.MemoryBudget, 0);
            using var reader = new DelimitedRecordReader(host, input.Descriptor, terminator,
                DelimitedRecordStorage.Retained, retained.Grow, keepBorrow: true, cancellationToken);
            LineEntry? previous = null;
            long number = 0;
            while (await reader.ReadNextAsync().ConfigureAwait(false) is { } record)
            {
                var before = retained.Bytes;
                var current = keyReader.Create(record.Content, ++number, retained);
                if (previous is { } last && (_unique
                    ? CompareSelectedKeys(last, current) >= 0
                    : CompareEntries(last, current) > 0))
                {
                    disorder = true;
                    reader.ReleaseBorrow();
                    if (_mode == SortMode.Check && !reader.ReadFailure.IsError)
                    {
                        var name = input.DisplayName.IsEmpty ? "-" : Utf8Text.Decode(input.DisplayName);
                        await diagnostics.WriteAsync(FormattableString.Invariant($"sort: {name}:{number}: disorder: "),
                            cancellationToken).ConfigureAwait(false);
                        await diagnostics.WriteAsync(record.Content, cancellationToken).ConfigureAwait(false);
                        await diagnostics.WriteAsync(new byte[] { terminator }, cancellationToken).ConfigureAwait(false);
                    }
                    break;
                }
                previous = current;
                retained.Resize(retained.Bytes - before + DelimitedRecordReader.RawReadBufferMemoryBytes
                    + DelimitedRecordReader.GetRetainedMemoryBytes(current.Line));
            }
            return new TextInputProcessingResult(reader.ReadFailure, DescriptorWriteResult.Open);
        }
    }

    /// <summary>
    /// Compares two line entries according to the configured sort mode.
    /// </summary>
    private int CompareEntries(LineEntry left, LineEntry right)
    {
        var comparison = CompareSelectedKeys(left, right);
        if (comparison != 0)
        {
            return comparison;
        }

        // Neither stable nor unique ordering reverses the input-order tie break.
        if (_unique || _stable)
            return left.InputIndex.CompareTo(right.InputIndex);

        comparison = left.Line.Span.SequenceCompareTo(right.Line.Span);
        return _reverse ? -comparison : comparison;
    }

    /// <summary>Compares all selected keys, without a whole-line or input-order tie-breaker.</summary>
    private int CompareSelectedKeys(LineEntry left, LineEntry right)
    {
        for (var index = 0; index < _keys.Count; index++)
        {
            var options = _keys[index].Comparison;
            var comparison = options.Mode switch
            {
                ComparisonMode.GeneralNumeric => CompareGeneral(left.GeneralKeys[index], right.GeneralKeys[index]),
                ComparisonMode.Numeric or ComparisonMode.HumanNumeric =>
                    left.Numbers[index].CompareTo(right.Numbers[index], left.Key(index), right.Key(index)),
                _ => CompareKeys(left.Key(index), right.Key(index), options)
            };
            if (comparison != 0)
                return options.Reverse ? -comparison : comparison;
        }

        return 0;

        // Local GNU sort groups NaN payloads by sign, negative first.
        static int CompareGeneral(ExtendedFloatingPoint a, ExtendedFloatingPoint b) =>
            a.Class == FloatingPointClass.Nan && b.Class == FloatingPointClass.Nan
                ? b.Negative.CompareTo(a.Negative)
                : a.CompareTo(b);
    }

    /// <summary>
    /// Compares key spans according to numeric/version/case rules.
    /// </summary>
    private static int CompareKeys(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right, ComparisonOptions options)
    {
        if (options.IgnoreLeadingBlanks)
        {
            left = AsciiByte.TrimLeadingSortBlanks(left);
            right = AsciiByte.TrimLeadingSortBlanks(right);
        }

        if (options.Mode == ComparisonMode.Version)
        {
            return VersionOrder.Compare(left, right, options.FoldCase);
        }

        if (options.Mode == ComparisonMode.Month)
        {
            return ParseMonth(left).CompareTo(ParseMonth(right));
        }

        return CompareBytes(left, right, options);

        static int ParseMonth(ReadOnlySpan<byte> value)
        {
            value = AsciiByte.TrimLeadingSortBlanks(value);
            if (value.Length < 3)
            {
                return 0;
            }

            var first = AsciiByte.ToLowerAscii(value[0]);
            var second = AsciiByte.ToLowerAscii(value[1]);
            var third = AsciiByte.ToLowerAscii(value[2]);
            return (first, second, third) switch
            {
                ((byte)'j', (byte)'a', (byte)'n') => 1,
                ((byte)'f', (byte)'e', (byte)'b') => 2,
                ((byte)'m', (byte)'a', (byte)'r') => 3,
                ((byte)'a', (byte)'p', (byte)'r') => 4,
                ((byte)'m', (byte)'a', (byte)'y') => 5,
                ((byte)'j', (byte)'u', (byte)'n') => 6,
                ((byte)'j', (byte)'u', (byte)'l') => 7,
                ((byte)'a', (byte)'u', (byte)'g') => 8,
                ((byte)'s', (byte)'e', (byte)'p') => 9,
                ((byte)'o', (byte)'c', (byte)'t') => 10,
                ((byte)'n', (byte)'o', (byte)'v') => 11,
                ((byte)'d', (byte)'e', (byte)'c') => 12,
                _ => 0
            };
        }
    }

    /// <summary>
    /// Compares two byte spans lexicographically with optional case folding.
    /// </summary>
    private static int CompareBytes(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right, ComparisonOptions options)
    {
        if (!options.FoldCase && !options.IgnoreNonprinting && !options.DictionaryOrder)
            return left.SequenceCompareTo(right);
        var leftIndex = 0;
        var rightIndex = 0;
        while (leftIndex < left.Length || rightIndex < right.Length)
        {
            if (!TryReadComparableByte(left, ref leftIndex, options, out var leftByte))
            {
                return TryReadComparableByte(right, ref rightIndex, options, out _) ? -1 : 0;
            }

            if (!TryReadComparableByte(right, ref rightIndex, options, out var rightByte))
            {
                return 1;
            }

            if (leftByte != rightByte)
            {
                return leftByte.CompareTo(rightByte);
            }
        }

        return 0;
    }

    private static bool TryReadComparableByte(ReadOnlySpan<byte> span, ref int index, ComparisonOptions options, out byte value)
    {
        while (index < span.Length)
        {
            value = span[index];
            if (options.FoldCase && value is >= (byte)'a' and <= (byte)'z')
                value -= 32;
            index++;

            if (options.IgnoreNonprinting && !IsPrintable(value))
            {
                continue;
            }

            if (options.DictionaryOrder && !IsDictionaryByte(value))
            {
                continue;
            }

            return true;
        }

        value = 0;
        return false;
    }

    private static bool IsPrintable(byte value) => value is >= 32 and <= 126;

    private static bool IsDictionaryByte(byte value) =>
        AsciiByte.IsSortBlank(value)
            || value is >= (byte)'0' and <= (byte)'9'
            or >= (byte)'a' and <= (byte)'z'
            or >= (byte)'A' and <= (byte)'Z';

    /// <summary> Holds the optional field separator as a non-null value. </summary>
    private readonly record struct FieldSeparator(bool IsCustom, byte Value);

    /// <summary>A parsed key awaiting global options that may appear later in the command.</summary>
    private readonly record struct KeySpecification(KeyPosition Start, KeyPosition? End, OrderFlags Modifiers);

    /// <summary>Holds a validated field range and its effective comparison options.</summary>
    private readonly record struct SortKey(KeyPosition Start, KeyPosition? End, ComparisonOptions Comparison);

    /// <summary>One-based field and byte. An end byte of zero selects through the current field.</summary>
    private readonly record struct KeyPosition(int Field, int Byte, bool SkipBlanks);

    // Retain every requested mode until we know whether this key inherits global options.
    [Flags]
    private enum OrderFlags
    {
        None = 0,
        IgnoreLeadingBlanks = 1,
        DictionaryOrder = 2,
        FoldCase = 4,
        IgnoreNonprinting = 8,
        Reverse = 16,
        GeneralNumeric = 32,
        HumanNumeric = 64,
        Month = 128,
        Numeric = 256,
        Version = 512
    }

    private enum ComparisonMode { Ordinal, GeneralNumeric, HumanNumeric, Month, Numeric, Version }

    private readonly record struct ComparisonOptions(
        ComparisonMode Mode, bool IgnoreLeadingBlanks, bool DictionaryOrder, bool FoldCase,
        bool IgnoreNonprinting, bool Reverse)
    {
        public static bool TryCreate(OrderFlags flags, out ComparisonOptions options)
        {
            const OrderFlags modes = OrderFlags.GeneralNumeric | OrderFlags.HumanNumeric
                | OrderFlags.Month | OrderFlags.Numeric | OrderFlags.Version;
            var mode = (flags & modes) switch
            {
                OrderFlags.None => ComparisonMode.Ordinal,
                OrderFlags.GeneralNumeric => ComparisonMode.GeneralNumeric,
                OrderFlags.HumanNumeric => ComparisonMode.HumanNumeric,
                OrderFlags.Month => ComparisonMode.Month,
                OrderFlags.Numeric => ComparisonMode.Numeric,
                OrderFlags.Version => ComparisonMode.Version,
                _ => (ComparisonMode?)null
            };
            if (mode == null || mode is not (ComparisonMode.Ordinal or ComparisonMode.Version)
                && (flags & (OrderFlags.DictionaryOrder | OrderFlags.IgnoreNonprinting)) != 0)
            {
                options = default;
                return false;
            }
            // Dictionary order keeps blanks, including tabs, even with -i.
            if ((flags & OrderFlags.DictionaryOrder) != 0)
                flags &= ~OrderFlags.IgnoreNonprinting;
            options = new ComparisonOptions(mode.Value, (flags & OrderFlags.IgnoreLeadingBlanks) != 0,
                (flags & OrderFlags.DictionaryOrder) != 0, (flags & OrderFlags.FoldCase) != 0,
                (flags & OrderFlags.IgnoreNonprinting) != 0, (flags & OrderFlags.Reverse) != 0);
            return true;
        }
    }

}
