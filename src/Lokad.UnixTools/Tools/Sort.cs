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
public sealed class Sort : IShellTool
{
    private static readonly ReadOnlyMemory<byte> HelpMessage = Utf8Text.Encode("""
        Usage: sort [OPTION]... [FILE]...
        Sort lines of text.

          -b, --ignore-leading-blanks     ignore leading blanks
          -d, --dictionary-order          consider only blanks and alphanumerics
          -f, --ignore-case               fold lower case to upper case characters
          -g, --general-numeric-sort      compare according to general numeric value
          -h, --human-numeric-sort        compare according to human-readable numeric value
          -i, --ignore-nonprinting        consider only printable characters
          -M, --month-sort                compare month names
          -n, --numeric-sort              compare according to leading numeric value
          -r, --reverse                   reverse the result of comparisons
          -u, --unique                    output only the first record with equal keys
          -V, --version-sort              natural sort of version numbers within text
          -z, --zero-terminated           end records with NUL, not newline
          -t, --field-separator=SEP       use SEP as the field separator
          -k, --key=KEY                   sort by KEY, FIELD[,FIELD]; repeat in priority order
              --help                      display this help and exit

        Key suffixes bdfghiMnrV override global ordering options for that key.
        General numeric (-g) uses 64 significant bits and extended range, with overflow to infinity and underflow to zero.
        Random sort (-R) is not supported because Lokad.UnixTools execution is deterministic.
        """);
    private readonly IReadOnlyList<ResolvedPath> _paths;
    private readonly FileDescriptor _stdIn;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;
    /// <summary>Gets whether records with equal selected keys are emitted only once.</summary>
    private readonly bool _unique;
    /// <summary>Gets whether records end with NUL instead of LF.</summary>
    private readonly bool _zeroTerminated;
    /// <summary> Gets whether the invocation prints help and exits. </summary>
    private readonly bool _printHelp;
    /// <summary> Gets the selected fields and comparison options in priority order. </summary>
    private readonly IReadOnlyList<SortKey> _keys;
    /// <summary> Gets whether whole-line tie-breakers are reversed. </summary>
    private readonly bool _reverse;
    /// <summary> Gets the field separator for key extraction. </summary>
    private readonly FieldSeparator _separator;

    private Sort(
        IReadOnlyList<ResolvedPath> paths,
        FileDescriptor stdIn,
        FileDescriptor stdOut,
        FileDescriptor stdErr,
        bool unique,
        bool zeroTerminated,
        bool printHelp,
        IReadOnlyList<SortKey> keys,
        bool reverse,
        FieldSeparator separator)
    {
        _paths = paths;
        _stdIn = stdIn;
        _stdOut = stdOut;
        _stdErr = stdErr;
        _unique = unique;
        _zeroTerminated = zeroTerminated;
        _printHelp = printHelp;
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

        var globalComparison = new ComparisonOptions(
            IgnoreLeadingBlanks: false,
            DictionaryOrder: false,
            FoldCase: false,
            GeneralNumeric: false,
            HumanNumeric: false,
            IgnoreNonprinting: false,
            MonthSort: false,
            Numeric: false,
            Reverse: false,
            Version: false);
        var separator = new FieldSeparator(IsCustom: false, Value: 0);

        if (invocation.Arguments.Count == 1 && invocation.Arguments[0].Bytes.Span.SequenceEqual("--help"u8))
        {
            return new Sort(
                [], invocation.StdIn, invocation.StdOut, invocation.StdErr,
                unique: false, zeroTerminated: false, printHelp: true,
                keys: [], reverse: false, separator: separator);
        }

        var unique = false;
        var zeroTerminated = false;
        var keyValues = new List<ShellValue>();
        var files = new List<RawShellPath>();
        var parser = new CommandLineOptionParser(invocation.Arguments, allowSingleDashLongOptions: false);
        while (parser.TryRead(out var item))
        {
            if (item.Kind == CommandLineOptionKind.Argument)
            {
                if (!invocation.TryDecodeArgument(item.ArgumentValue, out var pathText, out var decodeError))
                    return new Error(decodeError, invocation, 2);
                if (!RawShellPath.TryParse(pathText, out var path))
                {
                    return new Error(ByteMemoryBuilder.CreateUnaccounted(0).Append("sort: invalid value `"u8)
                        .Append(item.ArgumentValue.Bytes).Append("`\n"u8).ToMemory(), invocation, 2);
                }

                files.Add(path);
                continue;
            }

            var option = item.Kind == CommandLineOptionKind.ShortOption
                ? item.ShortName
                : GetLongOption(item.LongName.Bytes.Span);
            if (item.Kind == CommandLineOptionKind.LongOption && option == 0)
                return OptionError("unknown option "u8, item, "\n"u8);

            if (option is (byte)'t' or (byte)'k')
            {
                var value = item.Value;
                if (!item.HasValue
                    && !(item.Kind == CommandLineOptionKind.ShortOption && parser.TryReadShortGroupRemainder(out value))
                    && !parser.TryReadRaw(out value))
                {
                    return OptionError("option "u8, item, " expects a value\n"u8);
                }

                if (option == (byte)'k')
                {
                    keyValues.Add(value);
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

            switch (option)
            {
                case (byte)'u': unique = true; break;
                case (byte)'z': zeroTerminated = true; break;
                case (byte)'b': globalComparison = globalComparison with { IgnoreLeadingBlanks = true }; break;
                case (byte)'d': globalComparison = globalComparison with { DictionaryOrder = true }; break;
                case (byte)'f': globalComparison = globalComparison with { FoldCase = true }; break;
                case (byte)'g': globalComparison = globalComparison with { GeneralNumeric = true }; break;
                case (byte)'h': globalComparison = globalComparison with { HumanNumeric = true }; break;
                case (byte)'i': globalComparison = globalComparison with { IgnoreNonprinting = true }; break;
                case (byte)'M': globalComparison = globalComparison with { MonthSort = true }; break;
                case (byte)'n': globalComparison = globalComparison with { Numeric = true }; break;
                case (byte)'r': globalComparison = globalComparison with { Reverse = true }; break;
                case (byte)'V': globalComparison = globalComparison with { Version = true }; break;
                case (byte)'R':
                    return new Error("sort: random sort (-R) is not supported because Lokad.UnixTools execution is deterministic.\n"u8.ToArray(), invocation, 2);
                default:
                    return OptionError("unknown short option "u8, item, "\n"u8);
            }
        }

        var keys = new List<SortKey>();
        foreach (var keyValue in keyValues)
        {
            if (!invocation.TryDecodeArgument(keyValue, out var keyText, out var decodeError))
                return new Error(decodeError, invocation, 2);
            if (!TryParseKey(keyText, globalComparison, out var key, out var error))
                return new Error(Utf8Text.Encode(error), invocation, 2);
            keys.Add(key);
        }
        if (keys.Count == 0)
            keys.Add(new SortKey(0, 0, globalComparison));

        var paths = files.Select(f => PathResolution.ResolveReadArgument(f.Raw, invocation.CurrentDirectory)).ToList();
        return new Sort(
            paths, invocation.StdIn, invocation.StdOut, invocation.StdErr,
            unique, zeroTerminated, printHelp: false,
            keys, globalComparison.Reverse, separator);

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

        static bool TryParseKey(
            string key,
            ComparisonOptions globalComparison,
            out SortKey sortKey,
            out string error)
        {
            sortKey = default;
            error = string.Empty;

            var commaIndex = key.IndexOf(',');
            var startText = commaIndex < 0 ? key : key[..commaIndex];
            if (!TryParseKeyField(startText, out var keyStart, out var startModifiers))
            {
                error = "sort: invalid key\n";
                return false;
            }

            var keyEnd = 0;
            ReadOnlySpan<char> endModifiers = default;
            if (commaIndex >= 0)
            {
                var endText = key[(commaIndex + 1)..];
                if (endText.Length > 0)
                {
                    if (!TryParseKeyField(endText, out keyEnd, out endModifiers) || keyEnd < keyStart)
                    {
                        error = "sort: invalid key\n";
                        return false;
                    }
                }
            }

            // GNU sort inherits global options only when neither position has modifiers.
            var comparison = startModifiers.IsEmpty && endModifiers.IsEmpty
                ? globalComparison
                : new ComparisonOptions();
            if (!TryApplyKeyModifiers(key, keyStart, startModifiers, ref comparison, out error)
                || !TryApplyKeyModifiers(key, keyStart, endModifiers, ref comparison, out error))
            {
                return false;
            }

            // Without character offsets, an end-position 'b' does not move either boundary.
            comparison = comparison with
            {
                IgnoreLeadingBlanks = startModifiers.IsEmpty && endModifiers.IsEmpty
                    ? globalComparison.IgnoreLeadingBlanks
                    : startModifiers.Contains('b')
            };
            sortKey = new SortKey(keyStart, keyEnd, comparison);
            return true;
        }

        static bool TryParseKeyField(string text, out int field, out ReadOnlySpan<char> modifiers)
        {
            field = 0;
            var index = 0;
            while (index < text.Length && text[index] is >= '0' and <= '9')
            {
                index++;
            }

            modifiers = text.AsSpan(index);
            return index > 0 && int.TryParse(text.AsSpan(0, index), out field) && field > 0;
        }

        static bool TryApplyKeyModifiers(
            string key,
            int keyStart,
            ReadOnlySpan<char> suffix,
            ref ComparisonOptions keyComparison,
            out string error)
        {
            foreach (var modifier in suffix)
            {
                switch (modifier)
                {
                    case 'b':
                        keyComparison = keyComparison with { IgnoreLeadingBlanks = true };
                        continue;
                    case 'd':
                        keyComparison = keyComparison with { DictionaryOrder = true };
                        continue;
                    case 'f':
                        keyComparison = keyComparison with { FoldCase = true };
                        continue;
                    case 'g':
                        keyComparison = keyComparison with { GeneralNumeric = true };
                        continue;
                    case 'h':
                        keyComparison = keyComparison with { HumanNumeric = true };
                        continue;
                    case 'i':
                        keyComparison = keyComparison with { IgnoreNonprinting = true };
                        continue;
                    case 'M':
                        keyComparison = keyComparison with { MonthSort = true };
                        continue;
                    case 'n':
                        keyComparison = keyComparison with { Numeric = true };
                        continue;
                    case 'R':
                        error = "sort: random sort key modifier 'R' is not supported because Lokad.UnixTools execution is deterministic.\n";
                        return false;
                    case 'r':
                        keyComparison = keyComparison with { Reverse = true };
                        continue;
                    case 'V':
                        keyComparison = keyComparison with { Version = true };
                        continue;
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

    /// <summary>
    /// Executes the sort tool using the provided host.
    /// </summary>
    /// <remarks>
    /// Read failures report to stderr with the original file spelling, retain available
    /// records and continue later inputs with status 1: a best-effort policy, not GNU
    /// error/output parity. Memory-budget exhaustion takes precedence and emits no
    /// sorted output. Stopped diagnostics stop later inputs and output only when merged with stdout.
    /// Input files are closed without replacing prior failures; standard input remains borrowed.
    /// </remarks>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        if (_printHelp)
        {
            await host.WriteAsync(_stdOut, HelpMessage, cancellationToken).ConfigureAwait(false);
            return 0;
        }

        var hadError = false;
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        var lines = new List<LineEntry>();
        using var memory = new MemoryCapacity(host.MemoryBudget, 0);
        var conversionWorkspace = 0L;
        var hasGeneralNumeric = _keys.Any(key => key.Comparison.UsesGeneralNumeric);
        var terminator = _zeroTerminated ? (byte)'\0' : (byte)'\n';

        if (_paths.Count == 0)
        {
            var read = await ReadDescriptorAsync(_stdIn).ConfigureAwait(false);
            if (read.Error is { } error)
            {
                hadError = true;
                await ReportErrorAsync(ShellToolErrors.FormatReadError("sort", ReadOnlyMemory<byte>.Empty, error))
                    .ConfigureAwait(false);
            }
        }
        else
        {
            for (var index = 0; index < _paths.Count; index++)
            {
                if (!diagnostics.CanWriteTo(_stdOut))
                    break;

                var path = _paths[index];
                var opened = await host.OpenFileAsync(path.Lookup, cancellationToken).ConfigureAwait(false);
                if (opened.FileDescriptor is not { } openedDescriptor)
                {
                    await ReportErrorAsync(ShellToolErrors.FormatPathError("sort", path.Display, opened.Error))
                        .ConfigureAwait(false);
                    hadError = true;
                    continue;
                }

                var failed = false;
                try
                {
                    var read = await ReadDescriptorAsync(openedDescriptor).ConfigureAwait(false);
                    failed = read.IsError;
                    if (read.Error is { } error)
                    {
                        hadError = true;
                        await ReportErrorAsync(ShellToolErrors.FormatReadError("sort", path.Display, error))
                            .ConfigureAwait(false);
                    }
                }
                catch
                {
                    failed = true;
                    throw;
                }
                finally
                {
                    var closeError = await host.CloseOwnedDescriptorAsync(openedDescriptor, operationFailed: failed || hadError).ConfigureAwait(false);
                    if (closeError is { } error)
                    {
                        hadError = true;
                        await ReportErrorAsync(ShellToolErrors.FormatPathError("sort", path.Display, error)).ConfigureAwait(false);
                    }
                }
            }
        }

        if (!diagnostics.CanWriteTo(_stdOut))
            return 1;

        lines.Sort(CompareEntries);
        using var output = new ShellOutputBuffer(host, _stdOut, cancellationToken);
        for (var index = 0; index < lines.Count && output.IsOpen; index++)
        {
            if (_unique && index > 0 && CompareSelectedKeys(lines[index], lines[index - 1]) == 0)
                continue;

            await output.WriteAsync(lines[index].Line).ConfigureAwait(false);
            await output.WriteByteAsync(terminator).ConfigureAwait(false);
        }
        await output.FlushAsync().ConfigureAwait(false);

        return hadError || output.Result.IsError ? 1 : 0;

        ValueTask<DescriptorWriteResult> ReportErrorAsync(ReadOnlyMemory<byte> message) =>
            diagnostics.WriteAsync(message, cancellationToken);

        async ValueTask<ByteReadResult> ReadDescriptorAsync(FileDescriptor descriptor)
        {
            using var reader = new DelimitedRecordReader(
                host,
                descriptor,
                terminator,
                DelimitedRecordStorage.Retained,
                ReserveMemory,
                keepBorrow: true,
                cancellationToken);
            Action<long> reserveWorkspace = ReserveWorkspace;
            while (await reader.ReadNextAsync().ConfigureAwait(false) is { } record)
            {
                // Include list growth, array headers, key slices and cached general-numeric values.
                ReserveMemory(256L + (hasGeneralNumeric ? 48L : 16L) * _keys.Count);
                var keys = new ReadOnlyMemory<byte>[_keys.Count];
                var generalKeys = hasGeneralNumeric ? new ExtendedFloatingPoint[_keys.Count] : Array.Empty<ExtendedFloatingPoint>();
                for (var index = 0; index < _keys.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    keys[index] = ExtractKey(record.Content, _keys[index]);
                    if (_keys[index].Comparison.UsesGeneralNumeric)
                        generalKeys[index] = ExtendedFloatingPoint.ParseGeneral(keys[index].Span, reserveWorkspace, cancellationToken);
                }
                lines.Add(new LineEntry(record.Content, keys, generalKeys, lines.Count));
            }

            return reader.ReadFailure;

            void ReserveWorkspace(long bytes)
            {
                if (bytes > conversionWorkspace)
                {
                    ReserveMemory(bytes - conversionWorkspace);
                    conversionWorkspace = bytes;
                }
            }

            ReadOnlyMemory<byte> ExtractKey(ReadOnlyMemory<byte> line, SortKey key)
            {
                if (key.StartField <= 0)
                    return line;

                var span = line.Span;
                byte? separator = _separator.IsCustom ? _separator.Value : null;
                if (!ByteFields.TryGetField(
                        span,
                        key.StartField,
                        separator,
                        ByteFieldWhitespace.BlanksWithLeading,
                        out var start,
                        out _))
                {
                    return ReadOnlyMemory<byte>.Empty;
                }

                var end = line.Length;
                if (key.EndField > 0 && ByteFields.TryGetField(
                        span,
                        key.EndField,
                        separator,
                        ByteFieldWhitespace.BlanksWithLeading,
                        out _,
                        out var endField))
                {
                    end = endField;
                }

                return line.Slice(start, end - start);
            }
        }

        void ReserveMemory(long bytes)
        {
            memory.Grow(bytes);

            // Do not refund between files: records retain their backing buffers until output.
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

        // Unique mode disables whole-line comparison and keeps the first input record.
        if (_unique)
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
            var comparison = options.UsesGeneralNumeric
                ? left.GeneralKeys[index].CompareTo(right.GeneralKeys[index])
                : CompareKeys(left.Keys[index].Span, right.Keys[index].Span, options);
            if (comparison != 0)
                return options.Reverse ? -comparison : comparison;
        }

        return 0;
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

        if (options.Version)
        {
            return CompareVersion(left, right, options.FoldCase);
        }

        if (options.MonthSort)
        {
            return ParseMonth(left).CompareTo(ParseMonth(right));
        }

        if (options.HumanNumeric)
        {
            return CompareNumericKeys(left, right, humanNumeric: true);
        }

        if (options.Numeric)
        {
            return CompareNumericKeys(left, right, humanNumeric: false);
        }

        return CompareBytes(left, right, options);

        static int CompareNumericKeys(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right, bool humanNumeric)
        {
            var leftNumber = DecimalPrefix.Parse(left, DecimalPrefixSyntax.Numeric);
            var rightNumber = DecimalPrefix.Parse(right, DecimalPrefixSyntax.Numeric);
            var comparison = leftNumber.Sign.CompareTo(rightNumber.Sign);
            if (comparison != 0 || leftNumber.Sign == 0)
                return comparison;

            // Human sort compares suffix ranks, rather than converting sizes into byte quantities.
            if (humanNumeric)
            {
                comparison = SuffixRank(leftNumber.Suffix).CompareTo(SuffixRank(rightNumber.Suffix));
                if (comparison != 0)
                    return comparison * leftNumber.Sign;
            }

            comparison = CompareDigitValues(leftNumber.Whole, rightNumber.Whole);
            if (comparison == 0)
                comparison = leftNumber.Fraction.SequenceCompareTo(rightNumber.Fraction);
            return comparison * leftNumber.Sign;

            static int SuffixRank(byte suffix) => suffix == (byte)'k'
                ? 1
                : "KMGTPEZYRQ"u8.IndexOf(suffix) + 1;
        }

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

    /// <summary>Compares unsigned digit sequences exactly, without an integer-size limit.</summary>
    private static int CompareDigitValues(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
    {
        left = left.TrimStart((byte)'0');
        right = right.TrimStart((byte)'0');
        var comparison = left.Length.CompareTo(right.Length);
        return comparison != 0 ? comparison : left.SequenceCompareTo(right);
    }

    /// <summary>
    /// Compares two byte spans lexicographically with optional case folding.
    /// </summary>
    private static int CompareBytes(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right, ComparisonOptions options)
    {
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

        static bool TryReadComparableByte(ReadOnlySpan<byte> span, ref int index, ComparisonOptions options, out byte value)
        {
            while (index < span.Length)
            {
                value = options.FoldCase ? AsciiByte.ToLowerAscii(span[index]) : span[index];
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

        static bool IsPrintable(byte value) => value is >= 32 and <= 126;

        static bool IsDictionaryByte(byte value) =>
            AsciiByte.IsSortBlank(value)
                || value is >= (byte)'0' and <= (byte)'9'
                or >= (byte)'a' and <= (byte)'z'
                or >= (byte)'A' and <= (byte)'Z';
    }

    /// <summary>
    /// Compares two byte spans using version sort semantics.
    /// </summary>
    private static int CompareVersion(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right, bool foldCase)
    {
        var leftIndex = 0;
        var rightIndex = 0;

        while (leftIndex < left.Length || rightIndex < right.Length)
        {
            var leftIsDigit = leftIndex < left.Length && Integers.IsDigit(left[leftIndex]);
            var rightIsDigit = rightIndex < right.Length && Integers.IsDigit(right[rightIndex]);

            if (leftIsDigit && rightIsDigit)
            {
                var leftStart = leftIndex;
                var rightStart = rightIndex;

                while (leftIndex < left.Length && Integers.IsDigit(left[leftIndex]))
                {
                    leftIndex++;
                }

                while (rightIndex < right.Length && Integers.IsDigit(right[rightIndex]))
                {
                    rightIndex++;
                }

                var leftSlice = left.Slice(leftStart, leftIndex - leftStart);
                var rightSlice = right.Slice(rightStart, rightIndex - rightStart);

                var compare = CompareDigitValues(leftSlice, rightSlice);
                if (compare != 0)
                {
                    return compare;
                }

                compare = leftSlice.Length.CompareTo(rightSlice.Length);
                if (compare != 0)
                {
                    return compare;
                }

                continue;
            }

            if (leftIsDigit != rightIsDigit)
            {
                return leftIsDigit ? 1 : -1;
            }

            if (leftIndex >= left.Length || rightIndex >= right.Length)
            {
                break;
            }

            var leftByte = foldCase ? AsciiByte.ToLowerAscii(left[leftIndex]) : left[leftIndex];
            var rightByte = foldCase ? AsciiByte.ToLowerAscii(right[rightIndex]) : right[rightIndex];
            if (leftByte != rightByte)
            {
                return leftByte.CompareTo(rightByte);
            }

            leftIndex++;
            rightIndex++;
        }

        return left.Length.CompareTo(right.Length);
    }


    /// <summary> Holds the optional field separator as a non-null value. </summary>
    private readonly record struct FieldSeparator(bool IsCustom, byte Value);

    /// <summary>Holds a validated field range and its effective comparison options.</summary>
    private readonly record struct SortKey(int StartField, int EndField, ComparisonOptions Comparison);

    /// <summary> Holds the ordering options used for a selected sort key. </summary>
    private readonly record struct ComparisonOptions(
        bool IgnoreLeadingBlanks,
        bool DictionaryOrder,
        bool FoldCase,
        bool GeneralNumeric,
        bool HumanNumeric,
        bool IgnoreNonprinting,
        bool MonthSort,
        bool Numeric,
        bool Reverse,
        bool Version)
    {
        public bool UsesGeneralNumeric => GeneralNumeric && !Version && !MonthSort && !HumanNumeric;
    }

    /// <summary> Holds a delimiter-free line, its selected keys and its original input order. </summary>
    private readonly struct LineEntry
    {
        public LineEntry(
            ReadOnlyMemory<byte> line,
            IReadOnlyList<ReadOnlyMemory<byte>> keys,
            IReadOnlyList<ExtendedFloatingPoint> generalKeys,
            int inputIndex)
        {
            Line = line;
            Keys = keys;
            GeneralKeys = generalKeys;
            InputIndex = inputIndex;
        }

        public ReadOnlyMemory<byte> Line { get; }

        public IReadOnlyList<ReadOnlyMemory<byte>> Keys { get; }

        public IReadOnlyList<ExtendedFloatingPoint> GeneralKeys { get; }

        public int InputIndex { get; }
    }
}
