using System;
using System.Buffers;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

/// <summary> Translates, deletes, and squeezes bytes from standard input. </summary>
public sealed class Tr : IShellTool
{
    // Unlike GNU tr, cap each logical set at 1 MiB, including compact repeats,
    // before complement or truncation. Oversized sets report status 2.
    private const ulong MaximumSetLength = 1 << 20;
    // GNU excludes ulong.MaxValue from repeat counts.
    private const ulong MaximumRepeatCount = ulong.MaxValue - 1;
    // Bound diagnostic amplification independently of the logical set size.
    private const int MaximumWarningBytes = 4096;
    private const int MaximumDiagnosticPreviewBytes = 1024;
    private static ReadOnlySpan<byte> WarningLimitError => "warnings exceed 4 KiB"u8;

    // Unlike regex class fragments, tr requires byte order and every ASCII class.
    private static readonly IReadOnlyDictionary<string, byte[]> ClassBytes = new Dictionary<string, byte[]>
    {
        ["alnum"] = BuildClassBytes(((byte)'0', (byte)'9'), ((byte)'A', (byte)'Z'), ((byte)'a', (byte)'z')),
        ["alpha"] = BuildClassBytes(((byte)'A', (byte)'Z'), ((byte)'a', (byte)'z')),
        ["blank"] = [(byte)'\t', (byte)' '],
        ["cntrl"] = BuildClassBytes((0, 31), (127, 127)),
        ["digit"] = BuildClassBytes(((byte)'0', (byte)'9')),
        ["graph"] = BuildClassBytes(((byte)'!', (byte)'~')),
        ["lower"] = BuildClassBytes(((byte)'a', (byte)'z')),
        ["print"] = BuildClassBytes(((byte)' ', (byte)'~')),
        ["punct"] = BuildClassBytes(((byte)'!', (byte)'/'), ((byte)':', (byte)'@'), ((byte)'[', (byte)'`'), ((byte)'{', (byte)'~')),
        ["space"] = [(byte)'\t', (byte)'\n', (byte)'\v', (byte)'\f', (byte)'\r', (byte)' '],
        ["upper"] = BuildClassBytes(((byte)'A', (byte)'Z')),
        ["xdigit"] = BuildClassBytes(((byte)'0', (byte)'9'), ((byte)'A', (byte)'F'), ((byte)'a', (byte)'f'))
    };

    private static readonly ReadOnlyMemory<byte> HelpMessage = Utf8Text.Encode(
        "Usage: tr [OPTION]... STRING1 [STRING2]\n" +
        "Translate, squeeze, and/or delete characters from standard input.\n" +
        "\n" +
        "  -c, -C, --complement        use the complement of STRING1\n" +
        "  -d, --delete                delete characters in STRING1\n" +
        "  -s, --squeeze-repeats       replace repeated characters with one\n" +
        "  -t, --truncate-set1         truncate STRING1 to STRING2 length\n" +
        "      --help                  display this help and exit\n" +
        "      --version               output version information and exit\n");
    private static readonly ReadOnlyMemory<byte> VersionMessage = Utf8Text.Encode("tr (Lokad.UnixTools)\n");

    private readonly CommandInvocation _invocation;
    private readonly ReadOnlyMemory<byte> _message;
    private readonly ReadOnlyMemory<byte> _warnings;
    private readonly bool[] _deleteSet;
    private readonly bool[] _translateSet;
    private readonly byte[] _translation;
    private readonly bool[] _squeezeSet;

    private Tr(
        CommandInvocation invocation,
        ReadOnlyMemory<byte> message,
        ReadOnlyMemory<byte> warnings,
        bool[] deleteSet,
        bool[] translateSet,
        byte[] translation,
        bool[] squeezeSet)
    {
        _invocation = invocation;
        _message = message;
        _warnings = warnings;
        _deleteSet = deleteSet;
        _translateSet = translateSet;
        _translation = translation;
        _squeezeSet = squeezeSet;
    }

    /// <summary> Parses a tr invocation; returns null for other commands. </summary>
    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (invocation.CommandName != "tr" && !invocation.CommandName.EndsWith("/tr", StringComparison.Ordinal))
            return null;

        if (!invocation.TryChargeArgumentCopies(out var copyError))
            return new Error(copyError, invocation, 2);

        var complement = false;
        var delete = false;
        var squeeze = false;
        var truncate = false;
        var index = 0;
        var warnings = BoundedByteMemoryBuilder.CreateUnaccounted(0, MaximumWarningBytes);

        // Lokad.Cli would bind later option-looking tokens as options, but tr only parses
        // options before STRING1; later dash-prefixed tokens are operands.
        while (index < invocation.Arguments.Count)
        {
            var argument = invocation.Arguments[index].Bytes.Span;
            if (argument.SequenceEqual("--"u8))
            {
                index++;
                break;
            }
            if (argument.Length < 2 || argument[0] != '-')
                break;

            if (argument.StartsWith("--"u8))
            {
                var equals = argument.IndexOf((byte)'=');
                var name = equals < 0 ? argument[2..] : argument[2..equals];
                // All supported long options have distinct initial letters.
                var option = name.IsEmpty ? Option.Unknown : name[0] switch
                {
                    (byte)'c' when "complement"u8.StartsWith(name) => Option.Complement,
                    (byte)'d' when "delete"u8.StartsWith(name) => Option.Delete,
                    (byte)'s' when "squeeze-repeats"u8.StartsWith(name) => Option.Squeeze,
                    (byte)'t' when "truncate-set1"u8.StartsWith(name) => Option.Truncate,
                    (byte)'h' when "help"u8.StartsWith(name) => Option.Help,
                    (byte)'v' when "version"u8.StartsWith(name) => Option.Version,
                    _ => Option.Unknown
                };
                if (option == Option.Unknown)
                    return Failure(ByteMemoryBuilder.CreateUnaccounted(0).Append("unrecognized option "u8)
                        .Append(Quote(argument)).ToMemory().Span, usage: true, exitCode: 1);
                if (equals >= 0)
                    return Failure(ByteMemoryBuilder.CreateUnaccounted(0).Append("option '--"u8).Append(name)
                        .Append("' doesn't allow an argument"u8).ToMemory().Span, usage: true, exitCode: 1);
                switch (option)
                {
                    case Option.Complement: complement = true; break;
                    case Option.Delete: delete = true; break;
                    case Option.Squeeze: squeeze = true; break;
                    case Option.Truncate: truncate = true; break;
                    case Option.Help: return Special(HelpMessage);
                    case Option.Version: return Special(VersionMessage);
                }
            }
            else
            {
                foreach (var option in argument[1..])
                {
                    switch (option)
                    {
                        case (byte)'c':
                        case (byte)'C': complement = true; break;
                        case (byte)'d': delete = true; break;
                        case (byte)'s': squeeze = true; break;
                        case (byte)'t': truncate = true; break;
                        default:
                            return Failure(ByteMemoryBuilder.CreateUnaccounted(0).Append("invalid option -- '"u8)
                                .Append(option).Append((byte)'\'').ToMemory().Span, usage: true, exitCode: 1);
                    }
                }
            }
            index++;
        }

        var count = invocation.Arguments.Count - index;
        if (count == 0)
            return Failure("missing operand"u8, usage: true, exitCode: 1);
        var maximum = delete && !squeeze ? 1 : 2;
        if (count > maximum)
        {
            var error = ByteMemoryBuilder.CreateUnaccounted(0).Append("extra operand "u8)
                .Append(Quote(invocation.Arguments[index + maximum].Bytes.Span));
            if (delete && !squeeze)
                error.Append("\nOnly one string may be given when deleting without squeezing repeats."u8);
            return Failure(error.ToMemory().Span, usage: true, exitCode: 1);
        }
        if (count == 1 && (delete && squeeze || !delete && !squeeze))
        {
            var error = ByteMemoryBuilder.CreateUnaccounted(0).Append("missing operand after "u8)
                .Append(Quote(invocation.Arguments[index].Bytes.Span))
                .Append(delete
                    ? "\nTwo strings must be given when both deleting and squeezing repeats."u8
                    : "\nTwo strings must be given when translating."u8);
            return Failure(error.ToMemory().Span, usage: true, exitCode: 1);
        }

        var parseStatus = ParseArray(invocation.Arguments[index].Bytes.Span,
            isSecond: false, translating: false, fillTargetLength: 0, warnings, out var first, out var parseError);
        if (parseStatus != ArrayParseStatus.Success)
            return Failure(parseError.Span, usage: false, exitCode: parseStatus == ArrayParseStatus.LimitExceeded ? 2 : 1);
        var complementedClass = complement && first.Classes.Count > 0;
        if (complement)
            first = Complement(first);
        TrArray? second = null;
        if (count == 2)
        {
            parseStatus = ParseArray(invocation.Arguments[index + 1].Bytes.Span,
                isSecond: true, translating: !delete, first.Length, warnings, out second, out parseError);
            if (parseStatus != ArrayParseStatus.Success)
                return Failure(parseError.Span, usage: false, exitCode: parseStatus == ArrayParseStatus.LimitExceeded ? 2 : 1);
        }

        var deleteSet = new bool[256];
        var translateSet = new bool[256];
        var translation = new byte[256];
        var squeezeSet = new bool[256];

        if (delete)
            FillSet(deleteSet, first.GetRuns());
        else if (second != null)
        {
            if (!BuildTranslation(first, second, out var translationError))
                return Failure(translationError.Span, usage: false, exitCode: 1);
        }
        if (squeeze)
            FillSet(squeezeSet, (second ?? first).GetRuns());

        return new Tr(invocation, ReadOnlyMemory<byte>.Empty, warnings.ToMemory(),
            deleteSet, translateSet, translation, squeezeSet);

        Tr Special(ReadOnlyMemory<byte> message) =>
            new(invocation, message, ReadOnlyMemory<byte>.Empty, [], [], [], []);

        IShellTool Failure(ReadOnlySpan<byte> message, bool usage, int exitCode)
        {
            var output = ByteMemoryBuilder.CreateUnaccounted(0).Append(warnings.ToMemory())
                .Append("tr: "u8).Append(message).Append((byte)'\n');
            if (usage)
                output.Append("Try 'tr --help' for more information.\n"u8);
            return new Error(output.ToMemory(), invocation, exitCode);
        }

        static TrArray Complement(TrArray array)
        {
            var members = new bool[256];
            FillSet(members, array.GetRuns());
            var bytes = ByteMemoryBuilder.CreateUnaccounted(256);
            for (var value = 0; value <= byte.MaxValue; value++)
                if (!members[value])
                    bytes.Append((byte)value);
            return new TrArray(bytes.ToMemory(), [], (ulong)bytes.Length, [], endsWithCharacterClass: false);
        }

        bool BuildTranslation(TrArray array1, TrArray array2, out ReadOnlyMemory<byte> error)
        {
            error = ReadOnlyMemory<byte>.Empty;
            // Class offsets increase in both sets, including after filling a repeat.
            var firstClassIndex = 0;
            foreach (var secondClass in array2.Classes)
            {
                if (secondClass.Name is not ("lower" or "upper"))
                {
                    error = "when translating, the only character classes that may appear in\nstring2 are 'upper' and 'lower'"u8.ToArray();
                    return false;
                }
                // GNU checks alignment at ARRAY1's EOF, but not beyond it.
                if (secondClass.Start > array1.Length)
                    continue;
                while (firstClassIndex < array1.Classes.Count
                    && array1.Classes[firstClassIndex].Start < secondClass.Start)
                    firstClassIndex++;
                if (firstClassIndex == array1.Classes.Count
                    || array1.Classes[firstClassIndex].Start != secondClass.Start
                    || array1.Classes[firstClassIndex].Name is not ("lower" or "upper"))
                {
                    error = Utf8Text.Encode("misaligned [:" + secondClass.Name + ":] construct");
                    return false;
                }
            }
            if (!truncate && array1.Length > array2.Length)
            {
                if (array2.Length == 0)
                {
                    error = "when not truncating set1, string2 must be non-empty"u8.ToArray();
                    return false;
                }
                if (array2.EndsWithCharacterClass)
                {
                    error = "when translating with string1 longer than string2,\nthe latter string must not end with a character class"u8.ToArray();
                    return false;
                }
            }

            if (complementedClass)
            {
                var targetLength = truncate ? array2.Length : Math.Max(array1.Length, array2.Length);
                int value = -1;
                var homogeneous = true;
                foreach (var run in array2.GetRuns())
                {
                    if (run.Count == 0)
                        continue;
                    if (value >= 0 && value != run.Value)
                    {
                        homogeneous = false;
                        break;
                    }
                    value = run.Value;
                }
                if (targetLength != array1.Length || value < 0 || !homogeneous)
                {
                    error = "when translating with complemented character classes,\nstring2 must map all characters in the domain to one"u8.ToArray();
                    return false;
                }
            }

            // Zip runs instead of expanding repetitions or materializing padding.
            using var targets = array2.GetRuns().GetEnumerator();
            var target = default(ByteRun);
            var targetClassIndex = 0;
            ulong sourceOffset = 0;
            ulong targetUsed = 0;
            byte padding = 0;
            foreach (var source in array1.GetRuns())
            {
                // Validated case classes have 26 one-byte runs on each side.
                while (targetClassIndex < array2.Classes.Count
                    && sourceOffset >= array2.Classes[targetClassIndex].Start + 26)
                    targetClassIndex++;
                var inCaseClassTail = targetClassIndex < array2.Classes.Count
                    && sourceOffset > array2.Classes[targetClassIndex].Start;
                var remaining = source.Count;
                while (remaining > 0)
                {
                    while (targetUsed == target.Count)
                    {
                        if (!targets.MoveNext())
                        {
                            if (truncate)
                                return true;
                            // Every remaining source byte uses the last target byte.
                            target = new ByteRun(padding, MaximumSetLength);
                        }
                        else
                            target = targets.Current;
                        targetUsed = 0;
                    }
                    var consumed = Math.Min(remaining, target.Count - targetUsed);
                    // GNU same-case pairs only assign their first byte; the rest retain prior mappings.
                    if (!inCaseClassTail || source.Value != target.Value)
                    {
                        translateSet[source.Value] = true;
                        translation[source.Value] = target.Value;
                    }
                    padding = target.Value;
                    targetUsed += consumed;
                    remaining -= consumed;
                }
                sourceOffset += source.Count;
            }
            return true;
        }

        static ArrayParseStatus ParseArray(
            ReadOnlySpan<byte> text,
            bool isSecond,
            bool translating,
            ulong fillTargetLength,
            BoundedByteMemoryBuilder warnings,
            out TrArray array,
            out ReadOnlyMemory<byte> error)
        {
            // Stored bytes cannot exceed the logical cap plus one empty fill-repeat placeholder.
            var bytes = ByteMemoryBuilder.CreateUnaccounted(0);
            var repeats = new List<ByteRepeat>();
            var classes = new List<ClassExpansion>();
            ulong length = 0;
            var fillRepeat = -1;
            var fillClassIndex = 0;
            var index = 0;
            var classClose = -1;
            var equivalenceClose = -1;
            var repeatEnd = -1;
            var endsWithCharacterClass = false;
            Span<byte> previewBuffer = stackalloc byte[MaximumDiagnosticPreviewBytes + "... [truncated]"u8.Length];
            array = new TrArray(ReadOnlyMemory<byte>.Empty, [], 0, [], endsWithCharacterClass: false);
            error = ReadOnlyMemory<byte>.Empty;

            while (index < text.Length)
            {
                if (text[index..].StartsWith("[:"u8)
                    && FindClosingDelimiter(text, index + 2, (byte)':', ref classClose) < text.Length
                    && !HasRepeatPrefix(text, index + 2))
                {
                    if (!TryDecodePreview(text[(index + 2)..classClose], previewBuffer, warnings, out var nameBytes))
                    {
                        error = WarningLimitError.ToArray();
                        return ArrayParseStatus.LimitExceeded;
                    }
                    // Every supported class name fits in six ASCII bytes.
                    var className = nameBytes.Length <= 6 ? Encoding.ASCII.GetString(nameBytes) : string.Empty;
                    if (!ClassBytes.TryGetValue(className, out var classBytes))
                    {
                        error = ByteMemoryBuilder.CreateUnaccounted(0).Append("invalid character class "u8)
                            .Append(Quote(PrintableBytes(nameBytes, stringEscapes: true).Span)).ToMemory();
                        return ArrayParseStatus.InvalidOperand;
                    }
                    if (!TryAddLength(length, (ulong)classBytes.Length, out var expandedLength, out error))
                        return ArrayParseStatus.LimitExceeded;
                    classes.Add(new ClassExpansion(className, length));
                    bytes.Append(classBytes.AsSpan());
                    length = expandedLength;
                    index = classClose + 2;
                    endsWithCharacterClass = true;
                    continue;
                }

                if (text[index..].StartsWith("[="u8)
                    && FindClosingDelimiter(text, index + 2, (byte)'=', ref equivalenceClose) < text.Length
                    && !HasRepeatPrefix(text, index + 2))
                {
                    if (!TryDecodePreview(text[(index + 2)..equivalenceClose], previewBuffer, warnings, out var inner))
                    {
                        error = WarningLimitError.ToArray();
                        return ArrayParseStatus.LimitExceeded;
                    }
                    if (inner.Length != 1)
                    {
                        error = ByteMemoryBuilder.CreateUnaccounted(0).Append(PrintableBytes(inner, stringEscapes: true))
                            .Append(": equivalence class operand must be a single character"u8).ToMemory();
                        return ArrayParseStatus.InvalidOperand;
                    }
                    if (isSecond && translating)
                    {
                        error = "equivalence classes may not appear in string2 when translating"u8.ToArray();
                        return ArrayParseStatus.InvalidOperand;
                    }
                    if (!TryAddLength(length, 1, out length, out error))
                        return ArrayParseStatus.LimitExceeded;
                    bytes.Append(inner[0]);
                    index = equivalenceClose + 2;
                    endsWithCharacterClass = false;
                    continue;
                }

                if (text[index] == '[' && index + 1 < text.Length)
                {
                    // Record probe warnings only for a recognized repeat; literals are consumed below.
                    var repeatIndex = index + 1;
                    var value = ReadCharacter(text, ref repeatIndex, out var warning);
                    if (repeatIndex < text.Length && text[repeatIndex] == '*'
                        && FindRepeatEnd(text, repeatIndex + 1, ref repeatEnd) < text.Length
                        && text[repeatEnd] == ']')
                    {
                        if (!warnings.TryAppend(warning.Span))
                        {
                            error = WarningLimitError.ToArray();
                            return ArrayParseStatus.LimitExceeded;
                        }
                        var countBytes = text[(repeatIndex + 1)..repeatEnd];
                        if (!TryParseRepeatCount(countBytes, out var count))
                        {
                            error = ByteMemoryBuilder.CreateUnaccounted(0).Append("invalid repeat count "u8)
                                .Append(Quote(PrintableBytes(countBytes, stringEscapes: true).Span)).Append(" in [c*n] construct"u8).ToMemory();
                            return ArrayParseStatus.InvalidOperand;
                        }
                        if (count == 0)
                        {
                            if (!isSecond)
                            {
                                error = "the [c*] repeat construct may not appear in string1"u8.ToArray();
                                return ArrayParseStatus.InvalidOperand;
                            }
                            if (!translating)
                            {
                                error = "the [c*] construct may appear in string2 only when translating"u8.ToArray();
                                return ArrayParseStatus.InvalidOperand;
                            }
                            if (fillRepeat >= 0)
                            {
                                error = "only one [c*] repeat construct may appear in string2"u8.ToArray();
                                return ArrayParseStatus.InvalidOperand;
                            }
                            fillRepeat = repeats.Count;
                            fillClassIndex = classes.Count;
                        }
                        if (!TryAddLength(length, count, out length, out error))
                            return ArrayParseStatus.LimitExceeded;
                        if (count != 1)
                            repeats.Add(new ByteRepeat(bytes.Length, (int)count));
                        bytes.Append(value);
                        index = repeatEnd + 1;
                        endsWithCharacterClass = false;
                        continue;
                    }
                }

                if (!TryReadCharacter(text, ref index, warnings, out var character))
                {
                    error = WarningLimitError.ToArray();
                    return ArrayParseStatus.LimitExceeded;
                }
                if (index < text.Length - 1 && text[index] == '-')
                {
                    var rangeEndIndex = index + 1;
                    if (!TryReadCharacter(text, ref rangeEndIndex, warnings, out var rangeEnd))
                    {
                        error = WarningLimitError.ToArray();
                        return ArrayParseStatus.LimitExceeded;
                    }
                    if (character > rangeEnd)
                    {
                        error = ByteMemoryBuilder.CreateUnaccounted(0).Append("range-endpoints of '"u8)
                            .Append(PrintableBytes([character], stringEscapes: false)).Append((byte)'-')
                            .Append(PrintableBytes([rangeEnd], stringEscapes: false))
                            .Append("' are in reverse collating sequence order"u8).ToMemory();
                        return ArrayParseStatus.InvalidOperand;
                    }
                    if (!TryAddLength(length, (ulong)(rangeEnd - character + 1), out length, out error))
                        return ArrayParseStatus.LimitExceeded;
                    for (var value = (int)character; value <= rangeEnd; value++)
                        bytes.Append((byte)value);
                    index = rangeEndIndex;
                }
                else
                {
                    if (!TryAddLength(length, 1, out length, out error))
                        return ArrayParseStatus.LimitExceeded;
                    bytes.Append(character);
                }
                endsWithCharacterClass = false;
            }

            if (fillRepeat >= 0)
            {
                // Suffix bytes count toward the target; only this run supplies the deficit.
                var fillLength = fillTargetLength > length ? fillTargetLength - length : 0;
                repeats[fillRepeat] = repeats[fillRepeat] with { Count = (int)fillLength };
                length += fillLength;
                for (var classIndex = fillClassIndex; classIndex < classes.Count; classIndex++)
                    classes[classIndex] = classes[classIndex] with { Start = classes[classIndex].Start + fillLength };
            }
            array = new TrArray(bytes.ToMemory(), repeats, length, classes, endsWithCharacterClass);
            return ArrayParseStatus.Success;

            // [:*n] and [=*n] take precedence over a later class-closing delimiter.
            static bool HasRepeatPrefix(ReadOnlySpan<byte> text, int index)
            {
                if (index == text.Length || text[index++] != '*')
                    return false;
                while (index < text.Length && text[index] is >= (byte)'0' and <= (byte)'9')
                    index++;
                return index < text.Length && text[index] == ']';
            }

            static bool TryDecodePreview(
                ReadOnlySpan<byte> text, Span<byte> buffer, BoundedByteMemoryBuilder warnings,
                out ReadOnlySpan<byte> decoded)
            {
                // Decode names before lookup, but retain only a bounded preview for invalid names.
                var length = 0;
                var index = 0;
                var truncated = false;
                while (index < text.Length)
                {
                    if (!TryReadCharacter(text, ref index, warnings, out var value))
                    {
                        decoded = ReadOnlySpan<byte>.Empty;
                        return false;
                    }
                    if (length < MaximumDiagnosticPreviewBytes)
                        buffer[length++] = value;
                    else
                        truncated = true;
                }
                if (truncated)
                {
                    "... [truncated]"u8.CopyTo(buffer[length..]);
                    length += "... [truncated]"u8.Length;
                }
                decoded = buffer[..length];
                return true;
            }

            // Starts advance monotonically: cache both found delimiters and exhausted searches.
            // Bash structural scanners cannot be reused: tr has its own escape/bracket grammar.
            static int FindClosingDelimiter(ReadOnlySpan<byte> text, int start, byte marker, ref int close)
            {
                if (close >= start)
                    return close;
                for (close = start; close < text.Length; close++)
                {
                    if (text[close] == '\\')
                    {
                        if (close + 1 < text.Length)
                            close++;
                    }
                    else if (text[close] == marker && close + 1 < text.Length && text[close + 1] == ']')
                        return close;
                }
                return close;
            }

            static int FindRepeatEnd(ReadOnlySpan<byte> text, int start, ref int end)
            {
                if (end < start)
                {
                    // Any escape in the count makes this a literal, not a repeat construct.
                    var offset = text[start..].IndexOfAny((byte)']', (byte)'\\');
                    end = offset < 0 ? text.Length : start + offset;
                }
                return end;
            }

            static bool TryReadCharacter(
                ReadOnlySpan<byte> text, ref int index, BoundedByteMemoryBuilder warnings, out byte value)
            {
                value = ReadCharacter(text, ref index, out var warning);
                return warnings.TryAppend(warning.Span);
            }

            static byte ReadCharacter(ReadOnlySpan<byte> text, ref int index, out ReadOnlyMemory<byte> warning)
            {
                warning = ReadOnlyMemory<byte>.Empty;
                var value = text[index++];
                if (value != '\\')
                    return value;
                if (index == text.Length)
                {
                    warning = "tr: warning: an unescaped backslash at end of string is not portable\n"u8.ToArray();
                    return (byte)'\\';
                }

                value = text[index++];
                if (value is >= (byte)'0' and <= (byte)'7')
                {
                    var start = index - 1;
                    var number = value - '0';
                    while (index < text.Length && index - start < 3 && text[index] is >= (byte)'0' and <= (byte)'7')
                        number = number * 8 + text[index++] - '0';
                    if (number > byte.MaxValue)
                    {
                        index = start + 2;
                        number = (text[start] - '0') * 8 + text[start + 1] - '0';
                        var output = ByteMemoryBuilder.CreateUnaccounted(128)
                            .Append("tr: warning: the ambiguous octal escape \\"u8).Append(text.Slice(start, 3))
                            .Append(" is being\n\tinterpreted as the 2-byte sequence "u8);
                        AppendOctal(output, (byte)number);
                        warning = output.Append(", "u8).Append(text[start + 2]).Append((byte)'\n').ToMemory();
                    }
                    return (byte)number;
                }
                return value switch
                {
                    (byte)'a' => (byte)'\a',
                    (byte)'b' => (byte)'\b',
                    (byte)'f' => (byte)'\f',
                    (byte)'n' => (byte)'\n',
                    (byte)'r' => (byte)'\r',
                    (byte)'t' => (byte)'\t',
                    (byte)'v' => (byte)'\v',
                    _ => value
                };
            }

            static bool TryParseRepeatCount(ReadOnlySpan<byte> digits, out ulong count)
            {
                count = 0;
                if (digits.IsEmpty)
                    return true;

                // Radix selection precedes optional whitespace/sign handling in GNU tr.
                var numberBase = digits[0] == '0' ? 8 : 10;
                var digitIndex = 0;
                while (digitIndex < digits.Length
                    && AsciiByte.IsPosixWhitespace(digits[digitIndex]))
                    digitIndex++;
                if (digitIndex < digits.Length && digits[digitIndex] == '+')
                    digitIndex++;
                if (digitIndex == digits.Length)
                    return false;

                foreach (var value in digits[digitIndex..])
                {
                    if (!ShellEscapeDecoder.TryDigitValue((char)value, numberBase, out var digit)
                        || count > (MaximumRepeatCount - (ulong)digit) / (ulong)numberBase)
                        return false;
                    count = count * (ulong)numberBase + (ulong)digit;
                }
                return true;
            }

            static bool TryAddLength(ulong length, ulong addition, out ulong result, out ReadOnlyMemory<byte> error)
            {
                result = length;
                error = ReadOnlyMemory<byte>.Empty;
                if (addition > MaximumSetLength - length)
                {
                    error = "expanded character array exceeds 1 MiB"u8.ToArray();
                    return false;
                }
                result += addition;
                return true;
            }
        }
    }

    /// <summary> Executes the byte transformation using the provided host. </summary>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        if (!_message.IsEmpty)
            return (await host.WriteAsync(_invocation.StdOut, _message, cancellationToken).ConfigureAwait(false)).IsError ? 1 : 0;
        var diagnostics = new ShellDiagnosticWriter(host, _invocation.StdErr);
        if (!_warnings.IsEmpty)
        {
            var warning = await diagnostics.WriteAsync(_warnings, cancellationToken).ConfigureAwait(false);
            if (!diagnostics.CanWriteTo(_invocation.StdOut))
                return warning.IsError ? 1 : 0;
        }

        var hasPrevious = false;
        byte previous = 0;
        using var output = new ByteMemoryBuilder(0, host.MemoryBudget);
        while (true)
        {
            ByteReadResult result;
            using (var read = await host.ReadAsync(_invocation.StdIn, DescriptorReadRequest.UpTo(DescriptorReader.BufferSize), cancellationToken).ConfigureAwait(false))
            {
                result = read.Result;
                Transform(read.Content.Span);
                read.Consume(read.Content.Length);
            }
            var appended = DescriptorWriteResult.Open;
            if (output.Length > 0)
            {
                appended = await host.WriteAsync(_invocation.StdOut, output.ToMemory(), cancellationToken).ConfigureAwait(false);
                if (appended.IsError)
                    return 1;
            }
            // A failed read can supply usable bytes; publish them before diagnosing it.
            if (result.Error is { } error)
            {
                diagnostics.Observe(_invocation.StdOut, appended);
                await diagnostics.WriteAsync(ShellToolErrors.FormatReadError("tr", ReadOnlyMemory<byte>.Empty, error),
                    cancellationToken).ConfigureAwait(false);
                return 1;
            }
            if (result.ReachedEoF || !appended.CanAcceptMore)
                return diagnostics.Result.IsError ? 1 : 0;
        }

        void Transform(ReadOnlySpan<byte> input)
        {
            output.Truncate(0);
            foreach (var inputByte in input)
            {
                if (_deleteSet[inputByte])
                    continue;
                var outputByte = _translateSet[inputByte] ? _translation[inputByte] : inputByte;
                if (_squeezeSet[outputByte] && hasPrevious && previous == outputByte)
                    continue;
                output.Append(outputByte);
                hasPrevious = true;
                previous = outputByte;
            }
        }
    }

    private static void FillSet(bool[] set, IEnumerable<ByteRun> runs)
    {
        foreach (var run in runs)
            if (run.Count > 0)
                set[run.Value] = true;
    }

    // GNU diagnostic quoting is not executable shell quoting. Class/range names
    // first use byte-wise printable escapes; operands preserve printable UTF-8.
    private static ReadOnlyMemory<byte> Quote(ReadOnlySpan<byte> bytes)
    {
        var output = ByteMemoryBuilder.CreateUnaccounted(0).Append("‘"u8);
        for (var index = 0; index < bytes.Length;)
        {
            if (output.Length >= MaximumDiagnosticPreviewBytes)
            {
                output.Append("... [truncated]"u8);
                break;
            }
            var value = bytes[index];
            var escape = value == '\\' ? "\\\\"u8 : ControlEscape(value);
            if (!escape.IsEmpty)
            {
                output.Append(escape);
                index++;
            }
            else if (Rune.DecodeFromUtf8(bytes[index..], out var rune, out var length) == OperationStatus.Done
                && !Rune.IsControl(rune))
            {
                if (rune.Value == '’')
                    output.Append((byte)'\\');
                output.Append(bytes.Slice(index, length));
                index += length;
            }
            else
            {
                AppendOctal(output, value);
                index++;
            }
        }
        return output.Append("’"u8).ToMemory();
    }

    private static ReadOnlyMemory<byte> PrintableBytes(ReadOnlySpan<byte> bytes, bool stringEscapes)
    {
        var output = ByteMemoryBuilder.CreateUnaccounted(0);
        foreach (var value in bytes)
        {
            if (output.Length >= MaximumDiagnosticPreviewBytes)
            {
                output.Append("... [truncated]"u8);
                break;
            }
            var escape = stringEscapes ? ControlEscape(value) : ReadOnlySpan<byte>.Empty;
            if (!escape.IsEmpty)
                output.Append(escape);
            else if (value is >= 32 and <= 126)
                output.Append(value);
            else
                AppendOctal(output, value);
        }
        return output.ToMemory();
    }

    private static ReadOnlySpan<byte> ControlEscape(byte value) => value switch
    {
        (byte)'\a' => "\\a"u8,
        (byte)'\b' => "\\b"u8,
        (byte)'\f' => "\\f"u8,
        (byte)'\n' => "\\n"u8,
        (byte)'\r' => "\\r"u8,
        (byte)'\t' => "\\t"u8,
        (byte)'\v' => "\\v"u8,
        _ => ReadOnlySpan<byte>.Empty
    };

    private static void AppendOctal(ByteMemoryBuilder output, byte value)
    {
        UnixPathFormatting.WriteOctalEscape(value, output.AppendSpan(4));
    }

    private static byte[] BuildClassBytes(params (byte Start, byte End)[] ranges)
    {
        var bytes = ByteMemoryBuilder.CreateUnaccounted(0);
        foreach (var range in ranges)
            for (var value = (int)range.Start; value <= range.End; value++)
                bytes.Append((byte)value);
        return bytes.ToMemory().ToArray();
    }

    private enum ArrayParseStatus { Success, InvalidOperand, LimitExceeded }

    private enum Option { Unknown, Complement, Delete, Squeeze, Truncate, Help, Version }

    private readonly record struct ByteRun(byte Value, ulong Count);
    private readonly record struct ByteRepeat(int Offset, int Count);
    private readonly record struct ClassExpansion(string Name, ulong Start);

    private sealed class TrArray(
        ReadOnlyMemory<byte> bytes,
        IReadOnlyList<ByteRepeat> repeats,
        ulong length,
        IReadOnlyList<ClassExpansion> classes,
        bool endsWithCharacterClass)
    {
        public ulong Length { get; } = length;
        public IReadOnlyList<ClassExpansion> Classes { get; } = classes;
        public bool EndsWithCharacterClass { get; } = endsWithCharacterClass;

        public IEnumerable<ByteRun> GetRuns()
        {
            var repeatIndex = 0;
            for (var index = 0; index < bytes.Length; index++)
            {
                var count = repeatIndex < repeats.Count && repeats[repeatIndex].Offset == index
                    ? repeats[repeatIndex++].Count
                    : 1;
                yield return new ByteRun(bytes.Span[index], (ulong)count);
            }
        }
    }
}
