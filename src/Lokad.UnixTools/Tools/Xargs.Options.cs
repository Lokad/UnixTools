using System;
using System.Collections.Generic;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

public sealed partial class Xargs
{
    private static readonly ShellValue[] LongNames = TextToolIO.ByteOptionNames(
        "arg-file", "delimiter", "eof", "exit", "help", "interactive", "max-args", "max-chars", "max-lines",
        "max-procs", "no-run-if-empty", "null", "open-tty", "process-slot-var", "replace", "show-limits",
        "verbose", "version");

    /// <summary> Parses xargs invocations, leaving generated command arguments byte-valued. </summary>
    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (invocation.CommandName != "xargs"
            && !invocation.CommandName.EndsWith("/xargs", StringComparison.Ordinal))
            return null;

        long characters = 0;
        if (invocation.Arguments.Count <= CommandArgumentLimits.MaximumCount)
            foreach (var argument in invocation.Arguments)
                characters += System.Text.Encoding.UTF8.GetCharCount(argument.Bytes.Span);
        if (!TryCheckArgumentLimits(invocation.Arguments.Count, characters, out var limitError))
            return new Error(Utf8Text.Encode(limitError + "\n"), invocation, 2);

        if (!invocation.TryChargeArgumentCopies(out var copyError))
            return new Error(copyError, invocation, 2);

        var parser = new CommandLineOptionParser(invocation.Arguments, allowSingleDashLongOptions: false);
        byte? delimiter = null;
        ResolvedPath? argumentFile = null;
        ShellValue? endMarker = null;
        var runIfEmpty = true;
        Grouping? grouping = null;
        var processes = 1;
        var trace = false;
        int? maxBytes = null;
        var exitOnOverflow = false;
        var diagnostics = ByteMemoryBuilder.CreateUnaccounted(0);

        while (parser.TryRead(out var option))
        {
            TextToolIO.ExpandLongOption(ref option, LongNames);
            if (option.Kind == CommandLineOptionKind.Argument)
            {
                var arguments = new List<ShellValue>();
                while (parser.TryReadRaw(out var argument))
                    arguments.Add(argument);
                // Command names still cross a text-only host boundary.
                if (!option.ArgumentValue.TryGetUtf8Text(out var commandName))
                    return new Error("shell: text argument must be valid UTF-8\n"u8.ToArray(), invocation, 2);
                return Create(commandName, arguments, printHelp: false);
            }

            var isShortOption = option.Kind == CommandLineOptionKind.ShortOption;
            if (isShortOption ? option.ShortName is (byte)'x' or (byte)'t'
                : option.LongName.Bytes.Span.SequenceEqual("exit"u8) || option.LongName.Bytes.Span.SequenceEqual("verbose"u8))
            {
                if (option.HasValue)
                    return Fail(Utf8Text.Encode($"xargs: option '--{option.LongName.ToUtf8String()}' doesn't allow an argument\n"));
                if (option.ShortName == 't' || option.LongName.Bytes.Span.SequenceEqual("verbose"u8))
                    trace = true;
                else
                    exitOnOverflow = true;
                continue;
            }

            var limit = isShortOption ? (char)option.ShortName
                : option.LongName.Bytes.Span.SequenceEqual("max-args"u8) ? 'n'
                : option.LongName.Bytes.Span.SequenceEqual("max-lines"u8) ? 'l'
                : option.LongName.Bytes.Span.SequenceEqual("max-chars"u8) ? 's'
                : option.LongName.Bytes.Span.SequenceEqual("max-procs"u8) ? 'P' : '\0';
            if (limit is 'n' or 'L' or 'l' or 'P' or 's')
            {
                var value = option.Value;
                var attached = isShortOption ? parser.TryReadShortGroupRemainder(out value) : option.HasValue;
                if (!attached)
                {
                    if (limit == 'l')
                        value = ShellValue.FromText("1");
                    else if (!parser.TryReadRaw(out value))
                        return Fail(Utf8Text.Encode(isShortOption
                            ? $"xargs: option requires an argument -- '{limit}'\n"
                            : $"xargs: option '--{option.LongName.ToUtf8String()}' requires an argument\n"));
                }
                var error = ReadLimit(value, limit, out var count);
                if (!error.IsEmpty)
                    return Fail(error);
                switch (limit)
                {
                    case 'P': processes = count; break;
                    case 's': maxBytes = count; break;
                    case 'n' when grouping is ByReplacement && count == 1: break;
                    case 'n': GroupBy(new ByArguments(count), "--max-args/-n"); break;
                    default: GroupBy(new ByLines(count), limit == 'L' ? "-L" : "--max-lines/-l"); break;
                }
                continue;
            }

            if (isShortOption ? option.ShortName == 'a' : option.LongName.Bytes.Span.SequenceEqual("arg-file"u8))
            {
                var value = option.Value;
                var attached = isShortOption ? parser.TryReadShortGroupRemainder(out value) : option.HasValue;
                if (!TryReadRequiredValue(attached, value, out var file))
                    return Fail("xargs: option requires an argument -- 'a'\n"u8.ToArray());
                if (!invocation.TryDecodeArgument(file, out var pathText, out var error))
                    return new Error(error, invocation, 2);
                if (pathText == "-")
                    argumentFile = null;
                else if (PathResolution.TryResolveReadArgument(pathText, invocation.CurrentDirectory, out var path))
                    argumentFile = path;
                else
                    return Fail("xargs: invalid input path\n"u8.ToArray());
                continue;
            }

            if (isShortOption ? option.ShortName is (byte)'E' or (byte)'e' : option.LongName.Bytes.Span.SequenceEqual("eof"u8))
            {
                var value = option.Value;
                var attached = isShortOption ? parser.TryReadShortGroupRemainder(out value) : option.HasValue;
                if (!attached && option.ShortName == 'E' && !parser.TryReadRaw(out value))
                    return Fail("xargs: option requires an argument -- 'E'\n"u8.ToArray());
                endMarker = value.IsEmpty ? null : value;
                continue;
            }

            if (isShortOption ? option.ShortName == 'd' : option.LongName.Bytes.Span.SequenceEqual("delimiter"u8))
            {
                var optionName = isShortOption ? "-d" : "--delimiter";
                var attached = option.Value;
                var hasAttached = isShortOption
                    ? parser.TryReadShortGroupRemainder(out attached)
                    : option.HasValue;
                if (!TryReadRequiredValue(hasAttached, attached, out var value))
                    return Fail(isShortOption
                        ? "xargs: option requires an argument -- 'd'\n"u8.ToArray()
                        : "xargs: option '--delimiter' requires an argument\n"u8.ToArray());
                if (!TryParseDelimiter(value.Bytes.Span, out var parsedDelimiter))
                    return new Error(diagnostics.Append(Utf8Text.Encode(
                        $"xargs: invalid argument for {optionName} -- ")).Append(value.Bytes)
                        .Append((byte)'\n').ToMemory(), invocation, 1);
                delimiter = parsedDelimiter;
                continue;
            }

            if (option.Kind == CommandLineOptionKind.ShortOption)
            {
                switch (option.ShortName)
                {
                    case (byte)'0':
                        delimiter = 0;
                        break;
                    case (byte)'r':
                        runIfEmpty = false;
                        break;
                    case (byte)'i':
                        SetReplacement(parser.TryReadShortGroupRemainder(out var marker)
                            ? marker : ShellValue.FromText("{}"));
                        break;
                    case (byte)'I':
                        if (!TryReadRequiredValue(parser.TryReadShortGroupRemainder(out var attached), attached, out var value))
                            return Fail(ByteMemoryBuilder.CreateUnaccounted(0).Append("xargs: option requires an argument -- '"u8)
                                .Append(option.ShortName).Append("'\n"u8).ToMemory());
                        SetReplacement(value);
                        break;
                    default:
                        return Fail(ByteMemoryBuilder.CreateUnaccounted(0).Append("xargs: invalid option -- '"u8)
                            .Append(option.ShortName).Append("'\n"u8).ToMemory());
                }
                continue;
            }

            var name = option.LongName.Bytes.Span;
            if (name.SequenceEqual("null"u8) || name.SequenceEqual("no-run-if-empty"u8)
                || name.SequenceEqual("help"u8))
            {
                if (option.HasValue)
                    return Fail(ByteMemoryBuilder.CreateUnaccounted(0).Append("xargs: option '--"u8)
                        .Append(option.LongName.Bytes).Append("' doesn't allow an argument\n"u8).ToMemory());
                if (name.SequenceEqual("help"u8))
                    return Create(DefaultCommandName, [], printHelp: true);
                if (name.SequenceEqual("null"u8))
                    delimiter = 0;
                else
                    runIfEmpty = false;
            }
            else if (name.SequenceEqual("replace"u8))
                SetReplacement(option.HasValue ? option.Value : ShellValue.FromText("{}"));
            else
            {
                var error = ByteMemoryBuilder.CreateUnaccounted(0).Append("xargs: unrecognized option '--"u8)
                    .Append(option.LongName.Bytes);
                if (option.HasValue)
                    error.Append((byte)'=').Append(option.Value.Bytes);
                return Fail(error.Append("'\n"u8).ToMemory());
            }
        }
        return Create(DefaultCommandName, [], printHelp: false);

        IShellTool Create(string name, IReadOnlyList<ShellValue> initialArguments, bool printHelp)
        {
            if (!printHelp && processes != 1)
                return Fail("xargs: parallel command execution is not supported\n"u8.ToArray());
            if (!printHelp && endMarker != null && delimiter != null)
                diagnostics.Append("xargs: warning: the -E option has no effect if -0 or -d is used.\n\n"u8);
            return new Xargs(invocation, name, initialArguments, diagnostics.ToMemory(), delimiter,
                argumentFile, endMarker, runIfEmpty, printHelp,
                new DispatchOptions(grouping, maxBytes, exitOnOverflow, trace));
        }

        Error Fail(ReadOnlyMemory<byte> message) =>
            new(diagnostics.Append(message).Append(HelpHint).ToMemory(), invocation, 1);

        bool TryReadRequiredValue(bool hasAttached, ShellValue attached, out ShellValue value)
        {
            if (hasAttached)
            {
                value = attached;
                return true;
            }
            return parser.TryReadRaw(out value);
        }

        static bool TryParseDelimiter(ReadOnlySpan<byte> value, out byte delimiter)
        {
            delimiter = 0;
            // Literal delimiters are bytes; escapes retain the existing one-byte range.
            if (value.Length == 1)
            {
                delimiter = value[0];
                return true;
            }

            if (value.Length < 2 || value[0] != '\\')
                return false;

            var decoded = value[1] switch
            {
                (byte)'a' => '\a',
                (byte)'b' => '\b',
                (byte)'f' => '\f',
                (byte)'n' => '\n',
                (byte)'r' => '\r',
                (byte)'t' => '\t',
                (byte)'v' => '\v',
                (byte)'\\' => '\\',
                _ => -1
            };
            if (decoded >= 0)
            {
                delimiter = (byte)decoded;
                return true;
            }

            var hexadecimal = value[1] == 'x';
            var digits = value[(hexadecimal ? 2 : 1)..];
            // GNU xargs accepts a bare hex escape as NUL.

            var radix = hexadecimal ? 16 : 8;
            var number = 0;
            foreach (var character in digits)
            {
                var digit = character switch
                {
                    >= (byte)'0' and <= (byte)'9' => character - '0',
                    >= (byte)'a' and <= (byte)'f' => character - 'a' + 10,
                    >= (byte)'A' and <= (byte)'F' => character - 'A' + 10,
                    _ => -1
                };
                if (digit < 0 || digit >= radix)
                    return false;
                number = number * radix + digit;
                if (number > byte.MaxValue)
                    return false;
            }

            delimiter = (byte)number;
            return true;
        }

        void SetReplacement(ShellValue marker) => GroupBy(new ByReplacement(marker), "--replace/-I/-i");

        void GroupBy(Grouping next, string spelling)
        {
            if (grouping != null && grouping.GetType() != next.GetType())
                diagnostics.Append(Utf8Text.Encode($"xargs: warning: options {grouping.Name} and {spelling} are mutually exclusive, ignoring previous {grouping.Name} value\n"));
            grouping = next;
        }

        ReadOnlyMemory<byte> ReadLimit(ShellValue value, char option, out int count)
        {
            var bytes = value.Bytes.Span;
            var cursor = 0;
            while (cursor < bytes.Length && AsciiByte.IsPosixWhitespace(bytes[cursor]))
                cursor++;
            var negative = cursor < bytes.Length && bytes[cursor] == '-';
            if (cursor < bytes.Length && bytes[cursor] is (byte)'+' or (byte)'-')
                cursor++;

            var digitStart = cursor;
            count = 0;
            while (cursor < bytes.Length && char.IsAsciiDigit((char)bytes[cursor]))
            {
                var digit = bytes[cursor++] - '0';
                // Larger valid limits are equivalent for an int-indexed input list; keep checking all digits.
                count = count > (int.MaxValue - digit) / 10 ? int.MaxValue : count * 10 + digit;
            }
            if (cursor != bytes.Length || cursor == digitStart)
                return ByteMemoryBuilder.CreateUnaccounted(0).Append("xargs: invalid number \""u8).Append(value.Bytes)
                    .Append("\" for -"u8).Append((byte)option).Append(" option\n"u8).ToMemory();
            if (negative || count == 0)
            {
                var message = ByteMemoryBuilder.CreateUnaccounted(0).Append("xargs: value "u8).Append(value.Bytes)
                    .Append(" for -"u8).Append((byte)option).Append(" option should be >= 1\n"u8).ToMemory();
                if (option != 's')
                    return message;
                // GNU diagnoses the range immediately but a later -s can replace the
                // unusable size. A final zero fails the command-size check before I/O.
                diagnostics.Append(message);
                count = 0;
            }

            return ReadOnlyMemory<byte>.Empty;
        }
    }
}
