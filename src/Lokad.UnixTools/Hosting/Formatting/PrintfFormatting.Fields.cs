using System;
using System.Numerics;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Hosting.Formatting;

public static partial class PrintfFormatting
{
    internal readonly record struct FloatingField(FormatFlags Flags, int Width, int? Precision, char Conversion)
    {
        // A sign, prefix, signed 64-bit whole part and exponent fit in the
        // extra space even when precision is at its maximum.
        internal const int MaximumLength = MaximumFieldSize + 64;

        public bool TryFormat(Int128 scaled, long divisor, bool negativeZero, BoundedByteMemoryBuilder output) =>
            Formatter.TryFormatScaled(this, scaled, divisor, negativeZero, output);

        public bool TryFormat(ExtendedFloatingPoint value, BoundedByteMemoryBuilder output) =>
            Formatter.TryFormatExtended(this, value, output);
    }

    private sealed partial class Formatter
    {
        private enum FormattedNumberSign
        {
            None,
            Positive,
            Negative
        }

        private enum FormattedNumberPadding
        {
            SpaceOnly,
            ZeroAllowed
        }

        private readonly record struct FormattedNumber(
            string Text,
            string Prefix,
            FormattedNumberSign Sign,
            FormattedNumberPadding Padding);

        public static bool TryFormatScaled(FloatingField field, Int128 scaled, long divisor, bool negativeZero,
            BoundedByteMemoryBuilder output)
        {
            var magnitude = Int128.Abs(scaled);
            var negative = scaled < 0 || negativeZero;
            var alternate = (field.Flags & FormatFlags.Alternate) != 0;
            // Every supported integer is exactly representable in extended precision.
            if (divisor == 1 && field.Conversion is 'f' or 'F' && field.Precision == 0)
            {
                Span<char> digits = stackalloc char[21];
                if (!magnitude.TryFormat(digits, out var length, provider: Culture))
                    return false;
                if (alternate)
                    digits[length++] = '.';
                return TryAppendNumber(output, field.Flags, field.Width, digits[..length], "",
                    negative ? FormattedNumberSign.Negative : FormattedNumberSign.Positive, FormattedNumberPadding.ZeroAllowed);
            }
            var value = ExtendedFloatingPoint.FromRational((BigInteger)magnitude, divisor, negative, out _);
            return TryFormatExtended(field, value, output);
        }

        public static bool TryFormatExtended(FloatingField field, ExtendedFloatingPoint value, BoundedByteMemoryBuilder output)
        {
            var alternate = (field.Flags & FormatFlags.Alternate) != 0;
            return TryAppendNumber(output, field.Flags, field.Width,
                FloatingPointFormatResult.Format(value, field.Conversion, field.Precision, alternate));
        }

        private static bool TryAppendNumber(BoundedByteMemoryBuilder output, FormatFlags flags, int width, FormattedNumber number) =>
            TryAppendNumber(output, flags, width, number.Text, number.Prefix, number.Sign, number.Padding);

        private static bool TryAppendNumber(BoundedByteMemoryBuilder output, FormatFlags flags, int width,
            ReadOnlySpan<char> digits, string prefix, FormattedNumberSign numberSign, FormattedNumberPadding padding)
        {
            var sign = numberSign switch
            {
                FormattedNumberSign.Negative => "-",
                FormattedNumberSign.Positive when (flags & FormatFlags.PlusSign) != 0 => "+",
                FormattedNumberSign.Positive when (flags & FormatFlags.SpaceSign) != 0 => " ",
                _ => string.Empty
            };
            var spaces = Math.Max(0, width - sign.Length - prefix.Length - digits.Length);
            var left = (flags & FormatFlags.LeftJustify) != 0;
            var zero = padding == FormattedNumberPadding.ZeroAllowed && (flags & FormatFlags.ZeroPad) != 0 && !left;

            return (left || zero || output.TryAppend(spaces, (byte)' '))
                && AppendAscii(sign) && AppendAscii(prefix)
                && (!zero || output.TryAppend(spaces, (byte)'0'))
                && AppendAscii(digits)
                && (!left || output.TryAppend(spaces, (byte)' '));

            bool AppendAscii(ReadOnlySpan<char> text)
            {
                if (text.IsEmpty)
                    return true;
                Span<byte> bytes = stackalloc byte[256];
                while (!text.IsEmpty)
                {
                    var count = Math.Min(bytes.Length, text.Length);
                    System.Text.Encoding.ASCII.GetBytes(text[..count], bytes);
                    if (!output.TryAppend(bytes[..count]))
                        return false;
                    text = text[count..];
                }
                return true;
            }
        }
    }
}
