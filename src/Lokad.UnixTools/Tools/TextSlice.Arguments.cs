using System;
using System.Collections.Generic;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

internal sealed partial class TextSlice
{
    private static readonly ShellValue[] HeadNames = TextToolIO.ByteOptionNames(
        "bytes", "help", "lines", "quiet", "silent", "verbose", "version", "zero-terminated");
    private static readonly ShellValue[] TailNames = TextToolIO.ByteOptionNames(
        "bytes", "debug", "follow", "help", "lines", "max-unchanged-stats", "pid", "quiet", "retry", "silent",
        "sleep-interval", "verbose", "version", "zero-terminated");

    internal enum Command { Head, Tail }
    private enum Selection { Prefix, ExceptLast, Suffix, FromStart }
    private enum Unit { Lines, Bytes }
    private enum Headers { Automatic, Quiet, Verbose }

    internal static IShellTool Parse(CommandInvocation invocation, Command command)
    {
        var head = command == Command.Head;
        var name = head ? "head" : "tail";
        var selection = head ? Selection.Prefix : Selection.Suffix;
        var unit = Unit.Lines;
        var count = 10L;
        var headers = Headers.Automatic;
        var delimiter = (byte)'\n';
        var inputs = new List<TextInputOperand?>();
        var parser = new CommandLineOptionParser(invocation.Arguments, allowSingleDashLongOptions: false);
        var first = true;
        while (parser.TryRead(out var item))
        {
            TextToolIO.ExpandLongOption(ref item, head ? HeadNames : TailNames);
            if (item.Kind == CommandLineOptionKind.LongOption && !item.HasValue && item.LongName.Bytes.Span.SequenceEqual("help"u8))
            {
                var usage = $"Usage: {name} [OPTION]... [FILE]...\n"
                    + $"Print the {(head ? "first" : "last")} 10 lines of each file, or read standard input.\n"
                    + "  -n, --lines=N     select lines\n"
                    + "  -c, --bytes=N     select bytes\n"
                    + (head ? "  Use -N to omit the last N units.\n" : "  Use +N to start at unit N.\n")
                    + "  -q, --quiet, --silent   omit headers\n"
                    + "  -v, --verbose     always print headers\n"
                    + "  -z, --zero-terminated   use NUL as the record delimiter\n"
                    + "      --help        display this help\n";
                return new TextToolHelp(Utf8Text.Encode(usage), invocation.StdOut, failureExitCode: 1);
            }
            var initial = first;
            first = false;
            if (item.Kind == CommandLineOptionKind.Argument)
            {
                if (!invocation.TryDecodeArgument(item.ArgumentValue, out var path, out var error))
                    return new Error(error, invocation, 2);
                if (!head && initial && parser.ParsingOptions && path.StartsWith('+') &&
                    AllowsCompactTail(invocation.Arguments) && TryCompactStart(path.AsSpan(1), out var start, out var fromUnit))
                {
                    selection = Selection.FromStart;
                    count = start;
                    unit = fromUnit;
                    continue;
                }
                // Preserve the position of a rejected name for headers and partial output.
                inputs.Add(TextInputOperand.TryResolve(path, invocation.CurrentDirectory, out var input) ? input : null);
                continue;
            }

            var option = item.Kind == CommandLineOptionKind.ShortOption ? (char)item.ShortName
                : LongOption(item.LongName.Bytes.Span);
            if (item.HasValue && option is not ('n' or 'c'))
                return InvalidOption(item);
            switch (option)
            {
                case 'q': headers = Headers.Quiet; continue;
                case 'v': headers = Headers.Verbose; continue;
                case 'z': delimiter = 0; continue;
                case 'f' or 'F' when !head:
                    return new Error("tail: follow mode is not supported\n"u8.ToArray(), invocation, 2);
                case 'n' or 'c':
                    unit = option == 'c' ? Unit.Bytes : Unit.Lines;
                    break;
                case >= '0' and <= '9':
                    // Obsolete tail syntax only allows one following operand, optionally after --.
                    if (!initial || (!head && !AllowsCompactTail(invocation.Arguments)))
                        return InvalidOption(item);
                    break;
                default:
                    return InvalidOption(item);
            }

            var compact = char.IsAsciiDigit(option);
            var value = item.Value;
            if (!item.HasValue && !parser.TryReadShortGroupRemainder(out value) && !compact && !parser.TryReadRaw(out value))
                return Failure("missing option value");
            if (!invocation.TryDecodeArgument(value, out var text, out var decodeError))
                return new Error(decodeError, invocation, 2);

            ReadOnlySpan<char> magnitude = text;
            var multiplier = 1;
            if (compact)
            {
                if (!invocation.TryChargeArgumentCopies((long)text.Length + 1, out var limitError))
                    return new Error(limitError, invocation, 2);
                text = string.Concat([option], text.AsSpan());
                var digits = text.AsSpan().IndexOfAnyExceptInRange('0', '9');
                magnitude = text;
                if (digits >= 0)
                {
                    magnitude = text.AsSpan(0, digits);
                    if (!head && digits != text.Length - 1)
                        return Failure("invalid count");
                    foreach (var suffix in text.AsSpan(digits))
                    {
                        switch (suffix)
                        {
                            case 'l': unit = Unit.Lines; multiplier = 1; break;
                            case 'c': unit = Unit.Bytes; multiplier = 1; break;
                            case 'b':
                            case 'k' or 'm' when head:
                                unit = Unit.Bytes;
                                multiplier = suffix switch { 'b' => 512, 'k' => 1024, _ => 1024 * 1024 };
                                break;
                            case 'q' when head: headers = Headers.Quiet; break;
                            case 'v' when head: headers = Headers.Verbose; break;
                            case 'z' when head: delimiter = 0; break;
                            default: return Failure("invalid count");
                        }
                    }
                }
            }
            else
            {
                var negative = text.StartsWith('-');
                if (head)
                    selection = negative ? Selection.ExceptLast : Selection.Prefix;
                else if (text.StartsWith('+'))
                    selection = Selection.FromStart; // GNU tail retains this origin across later counts.
                if (negative)
                    magnitude = magnitude[1..];
            }
            if (!ScaledCount.TryParse(magnitude, saturate: true, out count))
                return Failure("invalid count");
            count = Multiply(count, multiplier);
        }

        return new TextSlice(invocation, inputs, selection, unit, count, delimiter,
            headers == Headers.Verbose || (headers == Headers.Automatic && inputs.Count > 1));

        Error Failure(string message) => new(Utf8Text.Encode($"{name}: {message}\n"), invocation, 1);

        Error InvalidOption(CommandLineOptionItem item)
        {
            var message = ByteMemoryBuilder.CreateUnaccounted(0).Append(Utf8Text.Encode($"{name}: invalid option -- -"));
            if (item.Kind == CommandLineOptionKind.ShortOption)
                message.Append(item.ShortName);
            else
                message.Append((byte)'-').Append(item.LongName.Bytes);
            return new Error(message.Append((byte)'\n').ToMemory(), invocation, 1);
        }

        static char LongOption(ReadOnlySpan<byte> name)
        {
            if (name.SequenceEqual("lines"u8)) return 'n';
            if (name.SequenceEqual("bytes"u8)) return 'c';
            if (name.SequenceEqual("quiet"u8) || name.SequenceEqual("silent"u8)) return 'q';
            if (name.SequenceEqual("verbose"u8)) return 'v';
            if (name.SequenceEqual("zero-terminated"u8)) return 'z';
            if (name.SequenceEqual("follow"u8)) return 'f';
            return '\0';
        }

        static long Multiply(long value, int factor) =>
            value > long.MaxValue / factor ? long.MaxValue : value * factor;

        static bool TryCompactStart(ReadOnlySpan<char> word, out long start, out Unit unit)
        {
            var suffix = !word.IsEmpty && word[^1] is 'l' or 'c' or 'b' ? word[^1] : '\0';
            var digits = suffix == '\0' ? word : word[..^1];
            unit = suffix is 'c' or 'b' ? Unit.Bytes : Unit.Lines;
            start = 10;
            if (!digits.IsEmpty && (digits.IndexOfAnyExceptInRange('0', '9') >= 0 ||
                !ScaledCount.TryParse(digits, saturate: true, out start)))
                return false;
            if (suffix == 'b')
                start = Multiply(start, 512);
            return true;
        }

        static bool AllowsCompactTail(IReadOnlyList<ShellValue> args) =>
            args.Count == 1 || (args.Count <= 3 && args[1].Bytes.Span.SequenceEqual("--"u8))
            || (args.Count == 2 && (args[1].Bytes.Length <= 1 || args[1].Bytes.Span[0] != '-'));
    }
}
