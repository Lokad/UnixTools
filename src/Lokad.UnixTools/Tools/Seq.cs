using System;
using System.Globalization;
using System.Numerics;
using System.Buffers.Text;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Cli;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Formatting;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

[Arguments("Prints a decimal sequence, one number per line.", ShortOptionSyntax = ShortOptionSyntax.AttachedValues,
    AllowSingleDashLongOptions = false)]
public partial record SeqArgs
{
    [Argument("Pad numbers with zeroes to equal width.", Short = 'w', Long = "equal-width", AllowRepeated = true)]
    public bool EqualWidth { get; init; }

    [Argument("Separate numbers with this string.", Short = 's', Long = "separator", ConsumeNextValueVerbatim = true)]
    public string? Separator { get; init; }

    [Argument("Format each number with one floating point directive.", Short = 'f', Long = "format", ConsumeNextValueVerbatim = true)]
    public string? Format { get; init; }

    [Argument("Display help.", Long = "help", AllowRepeated = true)]
    public bool Help { get; init; }

    [Argument("LAST, FIRST LAST, or FIRST INCREMENT LAST as decimals or hexadecimal integers.", Name = "number")]
    public string[] Numbers { get; init; } = [];
}

/// <summary>Streams decimal sequences through the shell's bounded output buffer.</summary>
public sealed class Seq : IShellTool
{
    private static readonly string[] LongNames = TextToolIO.GnuOptionNames<SeqArgs>();

    private static readonly ReadOnlyMemory<byte> HelpText = Utf8Text.Encode("""
        Usage: seq [OPTION]... LAST
           or: seq [OPTION]... FIRST LAST
           or: seq [OPTION]... FIRST INCREMENT LAST
        Print signed decimal numbers, one per line.
        FIRST and INCREMENT default to 1; INCREMENT must be nonzero.
          -s, --separator=STR  separate numbers with STR instead of newline
          -f, --format=FORMAT  use one printf floating point conversion per number
          -w, --equal-width  pad numbers with zeroes to equal width
              --help         display this help and exit
        Options precede numbers. Values must be in the signed 64-bit range with
        at most 18 fractional digits after scaling. Decimal exponents and signed
        hexadecimal integers with a 0x prefix are supported.

        """);

    private readonly CommandInvocation _invocation;
    private readonly Sequence _range;
    private readonly int _width;
    private readonly ReadOnlyMemory<byte> _separator;
    private readonly NumberFormat? _format;

    private sealed record NumberFormat(ReadOnlyMemory<byte> Prefix, PrintfFormatting.FloatingField Field, ReadOnlyMemory<byte> Suffix);

    private Seq(CommandInvocation invocation, Sequence range, int width,
        ReadOnlyMemory<byte> separator, NumberFormat? format)
    {
        _invocation = invocation;
        _range = range;
        _width = width;
        _separator = separator;
        _format = format;
    }

    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (invocation.CommandName != "seq")
            return null;

        try
        {
            if (!TextToolIO.TryGetGnuArguments(invocation, LongNames,
                [('s', "separator"), ('f', "format")],
                out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            var arguments = new List<string>(textArguments);
            // seq stops parsing options at its first number. Mark that boundary for
            // Lokad.Cli so negative operands are not interpreted as short options.
            for (var index = 0; index < arguments.Count; index++)
            {
                var argument = arguments[index];
                if (argument == "--")
                    break;
                if (argument is "--format" or "--separator"
                    || (argument.StartsWith('-') && argument.AsSpan(1).TrimStart('w') is ['s' or 'f']))
                {
                    // A separate option value may itself look like a negative endpoint.
                    index++;
                    continue;
                }
                if (!argument.StartsWith('-') || argument is ['-', '.' or >= '0' and <= '9', ..])
                {
                    arguments.Insert(index, "--");
                    break;
                }
            }

            var args = Parser.Parse<SeqArgs>(arguments);
            if (args.Help)
                return new TextToolHelp(HelpText, invocation.StdOut, failureExitCode: 1);
            NumberFormat? format = null;
            if (args.Format != null)
            {
                if (args.EqualWidth)
                    return new Error("seq: cannot combine --format and --equal-width\n"u8.ToArray(), invocation, 1);
                if (!TryParseFormat(args.Format, out format))
                    return new Error("seq: expected one floating point conversion in format\n"u8.ToArray(), invocation, 1);
            }
            if (args.Numbers.Length is < 1 or > 3)
                return new Error(Utf8Text.Encode("seq: expected LAST, FIRST LAST, or FIRST INCREMENT LAST\n"), invocation, 1);

            Span<Operand> numbers = stackalloc Operand[3];
            for (var index = 0; index < args.Numbers.Length; index++)
            {
                if (!Operand.TryParse(args.Numbers[index], out numbers[index]))
                    return new Error("seq: invalid or out-of-range number\n"u8.ToArray(), invocation, 1);
            }

            var first = args.Numbers.Length == 1 ? Operand.One : numbers[0];
            var increment = args.Numbers.Length == 3 ? numbers[1] : Operand.One;
            var last = numbers[args.Numbers.Length - 1];
            if (increment.Value == 0)
                return new Error("seq: increment must be nonzero\n"u8.ToArray(), invocation, 1);

            var precision = Math.Max(first.Precision, increment.Precision);
            var width = args.EqualWidth
                ? Math.Max(first.WholeWidth, last.WholeWidth) + (precision == 0 ? 0 : precision + 1)
                : 0;
            var scale = Math.Max(precision, last.Precision);
            var range = new Sequence(first.AtScale(scale), increment.AtScale(scale),
                last.AtScale(scale), precision, PowerOfTen(scale - precision), first.NegativeZero);
            return new Seq(invocation, range, width, Utf8Text.Encode(args.Separator ?? "\n"), format);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"seq: {ex.Message}\n"), invocation, 1);
        }
    }

    // A more precise last operand affects the bound but never adds trailing zeros to the output.
    private readonly record struct Sequence(Int128 First, Int128 Increment, Int128 Last, int Precision, long Divisor, bool StartsAtNegativeZero);

    // GNU evaluates first + index * step in extended precision. The rounded
    // product affects both hexadecimal output and decimal rounding ties.
    private readonly record struct FormattedProgression(ExtendedFloatingPoint First,
        ExtendedFloatingPoint Step, ExtendedFloatingPoint Last)
    {
        public static FormattedProgression? Create(Sequence range, long divisor)
        {
            var scale = range.Divisor * divisor;
            if (range.First % scale == 0 && range.Increment % scale == 0)
                return null;
            return new FormattedProgression(Convert(range.First, range.StartsAtNegativeZero),
                Convert(range.Increment, false), Convert(range.Last, false));

            ExtendedFloatingPoint Convert(Int128 value, bool negativeZero) =>
                ExtendedFloatingPoint.FromRational((BigInteger)Int128.Abs(value), scale, value < 0 || negativeZero, out _);
        }

        public ExtendedFloatingPoint At(Int128 index)
        {
            if (index == 0)
                return First;
            var product = Round((BigInteger)index * Step.Significand, Step.Exponent - 63);
            if (First.Significand == 0)
                return product with { Negative = Step.Negative };

            var exponent = Math.Min(First.Exponent, product.Exponent);
            var left = (BigInteger)First.Significand << (First.Exponent - exponent);
            var right = (BigInteger)product.Significand << (product.Exponent - exponent);
            return Round((First.Negative ? -left : left) + (Step.Negative ? -right : right), exponent - 63);

            static ExtendedFloatingPoint Round(BigInteger significand, int power)
            {
                var value = ExtendedFloatingPoint.FromRational(BigInteger.Abs(significand), BigInteger.One,
                    significand.Sign < 0, out _);
                return value.Significand == 0 ? value : value with { Exponent = value.Exponent + power };
            }
        }
    }

    private static long PowerOfTen(int exponent)
    {
        long result = 1;
        for (var i = 0; i < exponent; i++)
            result *= 10;
        return result;
    }

    // Scaling an Int64 by 10^18 leaves enough headroom in Int128 for a step past either endpoint.
    private readonly record struct Operand(Int128 Value, int Precision, int WholeWidth, bool NegativeZero)
    {
        public static Operand One => new(1, 0, 1, false);
        public Int128 AtScale(int precision) => Value * PowerOfTen(precision - Precision);

        public static bool TryParse(ReadOnlySpan<char> text, out Operand operand)
        {
            operand = default;
            var negative = text.StartsWith("-");
            if (negative || text.StartsWith("+"))
                text = text[1..];

            // Hexadecimal operands contribute no source padding to -w.
            // Parse the unsigned magnitude so the negative limit remains exact.
            if (text is ['0', 'x' or 'X', ..])
            {
                if (text.Contains('\0') || !ulong.TryParse(text[2..], NumberStyles.AllowHexSpecifier,
                        CultureInfo.InvariantCulture, out var magnitude) ||
                    magnitude > (negative ? 1UL << 63 : (ulong)long.MaxValue))
                    return false;
                operand = new Operand(negative ? -(Int128)magnitude : magnitude, 0, 1, negative && magnitude == 0);
                return true;
            }

            var exponent = 0;
            var e = text.IndexOfAny('e', 'E');
            if (e >= 0)
            {
                var suffix = text[(e + 1)..];
                if (suffix.Contains('\0') || !int.TryParse(suffix, NumberStyles.AllowLeadingSign,
                        CultureInfo.InvariantCulture, out exponent) || exponent is < -18 or > 36)
                    return false;
                text = text[..e];
            }

            var dot = text.IndexOf('.');
            if (text.IsEmpty || text.SequenceEqual("."))
                return false;
            var whole = dot < 0 ? text.Length : dot;
            var precision = (dot < 0 ? 0 : text.Length - dot - 1) - exponent;
            if (precision > 18)
                return false;
            var limit = (negative ? -(Int128)long.MinValue : long.MaxValue) * PowerOfTen(Math.Max(precision, 0));
            Int128 value = 0;
            for (var index = 0; index < text.Length; index++)
            {
                if (index == dot)
                    continue;
                if (!char.IsAsciiDigit(text[index]))
                    return false;
                value = value * 10 + (text[index] - '0');
                if (value > limit)
                    return false;
            }
            while (precision < 0)
            {
                value *= 10;
                if (value > limit)
                    return false;
                precision++;
            }
            operand = new Operand(negative ? -value : value, precision,
                Math.Max(1, whole + Math.Max(0, exponent)) + (negative ? 1 : 0), negative && value == 0);
            return true;
        }
    }

    // seq treats backslashes literally, recognizes %% and accepts exactly one floating
    // point directive. Parse literals and the fixed directive once for the whole sequence.
    private static bool TryParseFormat(string text, out NumberFormat? format)
    {
        format = null;
        int start = -1, end = -1;
        var field = default(PrintfFormatting.FloatingField);
        for (var index = 0; index < text.Length; index++)
        {
            if (text[index] != '%')
                continue;
            if (index + 1 < text.Length && text[index + 1] == '%')
            {
                index++;
                continue;
            }
            if (start >= 0)
                return false;
            start = index++;
            var flags = PrintfFormatting.FormatFlags.None;
            while (index < text.Length)
            {
                var flag = PrintfFormatting.ReadFlag(text[index]);
                if (flag == PrintfFormatting.FormatFlags.None)
                    break;
                flags |= flag;
                index++;
            }
            if (!ReadFieldSize(ref index, out var width))
                return false;
            int? precision = null;
            if (index < text.Length && text[index] == '.')
            {
                index++;
                if (!ReadFieldSize(ref index, out var places))
                    return false;
                precision = places;
            }
            if (index < text.Length && text[index] == 'L')
                index++;
            if (index == text.Length || !"aAeEfFgG".Contains(text[index]))
                return false;
            field = new PrintfFormatting.FloatingField(flags, width, precision, text[index]);
            end = index + 1;
        }
        if (start < 0)
            return false;
        format = new NumberFormat(Utf8Text.Encode(text[..start].Replace("%%", "%", StringComparison.Ordinal)),
            field, Utf8Text.Encode(text[end..].Replace("%%", "%", StringComparison.Ordinal)));
        return true;

        bool ReadFieldSize(ref int cursor, out int size)
        {
            size = 0;
            var first = cursor;
            while (cursor < text.Length && char.IsAsciiDigit(text[cursor]))
                cursor++;
            return first == cursor || (int.TryParse(text.AsSpan(first, cursor - first),
                NumberStyles.None, CultureInfo.InvariantCulture, out size) && size <= PrintfFormatting.MaximumFieldSize);
        }
    }

    private static int FormatValue(Int128 value, int precision, Span<byte> number)
    {
        if (precision == 0 && Utf8Formatter.TryFormat((long)value, number, out var length))
            return length;

        var offset = value < 0 ? 1 : 0;
        if (offset > 0)
            number[0] = (byte)'-';
        if (!Int128.Abs(value).TryFormat(number[offset..], out var digits, provider: CultureInfo.InvariantCulture))
            throw new InvalidOperationException("The decimal output buffer was too small.");
        var point = offset + Math.Max(1, digits - precision);
        var end = point + 1 + precision;
        var fraction = Math.Min(precision, digits);
        number.Slice(offset + digits - fraction, fraction).CopyTo(number[(end - fraction)..]);
        if (digits <= precision)
            number[offset..(end - fraction)].Fill((byte)'0');
        number[point] = (byte)'.';
        return end;
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var output = new ShellOutputBuffer(host, _invocation.StdOut, cancellationToken);
        // A sign, 19 whole digits, a decimal point and at most 18 fractional digits.
        var number = _format == null ? new byte[39] : Array.Empty<byte>();
        using var field = _format == null ? null : new BoundedByteMemoryBuilder(0, PrintfFormatting.FloatingField.MaximumLength, host.MemoryBudget);
        var divisor = PowerOfTen(_range.Precision);
        var progression = _format == null ? null : FormattedProgression.Create(_range, divisor);
        Int128 index = 0;
        var emitted = false;
        for (var value = _range.First;
             output.IsOpen && (_range.Increment > 0 ? value <= _range.Last : value >= _range.Last);
             value += _range.Increment)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var negativeZero = !emitted && _range.StartsAtNegativeZero;
            var scaled = _range.Divisor == 1 ? value : value / _range.Divisor;
            if (_format is { } format && field != null)
            {
                field.Reset(PrintfFormatting.FloatingField.MaximumLength);
                bool formatted;
                try
                {
                    if (progression is { } sequence)
                    {
                        var term = sequence.At(index++);
                        formatted = format.Field.TryFormat(term, field);
                        // If binary rounding just crossed the endpoint, GNU
                        // includes it only when the printed number reads back
                        // as the requested limit, without trailing padding.
                        if (formatted && value == _range.Last &&
                            (sequence.Step.Negative ? term.CompareTo(sequence.Last) < 0 : term.CompareTo(sequence.Last) > 0))
                        {
                            using var memory = new MemoryCapacity(host.MemoryBudget, 0);
                            var text = field.ToMemory();
                            if (text.Span.EndsWith(" "u8) ||
                                ExtendedFloatingPoint.ParseGeneral(text.Span, memory.Grow, cancellationToken).CompareTo(sequence.Last) != 0)
                                break;
                        }
                    }
                    else
                        formatted = format.Field.TryFormat(scaled, divisor, negativeZero, field);
                }
                catch (MemoryBudgetExceededException)
                {
                    formatted = false;
                }
                if (!formatted)
                {
                    await output.FlushAsync().ConfigureAwait(false);
                    await new ShellDiagnosticWriter(host, _invocation.StdErr)
                        .WriteAsync("seq: numeric formatting failed\n"u8.ToArray(), output, cancellationToken)
                        .ConfigureAwait(false);
                    return 1;
                }
            }

            if (emitted)
            {
                await output.WriteAsync(_separator).ConfigureAwait(false);
                if (!output.IsOpen)
                    break;
            }
            emitted = true;

            if (_format is { } display && field != null)
            {
                await output.WriteAsync(display.Prefix).ConfigureAwait(false);
                await output.WriteAsync(field.ToMemory()).ConfigureAwait(false);
                await output.WriteAsync(display.Suffix).ConfigureAwait(false);
                continue;
            }

            var initialSign = negativeZero ? 1 : 0;
            if (negativeZero)
                number[0] = (byte)'-';
            var length = initialSign + FormatValue(scaled, _range.Precision, number.AsSpan(initialSign));
            var signLength = 0;
            if (_width > length)
            {
                if (number[0] == (byte)'-')
                {
                    await output.WriteByteAsync((byte)'-').ConfigureAwait(false);
                    signLength = 1;
                }
                await output.WriteRepeatedByteAsync((byte)'0', _width - length).ConfigureAwait(false);
            }
            await output.WriteAsync(number.AsMemory(signLength, length - signLength)).ConfigureAwait(false);
        }
        if (emitted && output.IsOpen)
            await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
        await output.FlushAsync().ConfigureAwait(false);
        if (output.Result.IsError)
            await new ShellDiagnosticWriter(host, _invocation.StdErr).ReportOutputFailureAsync(
                "seq", _invocation.StdOut, output.Result, cancellationToken).ConfigureAwait(false);
        return output.Result.IsError ? 1 : 0;
    }
}
