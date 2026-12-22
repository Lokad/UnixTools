using System;
using System.Text;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Hosting.Formatting;

public static partial class PrintfFormatting
{
    private sealed partial class Formatter
    {
        private long ParseSigned(string argument)
        {
            if (TryParseCharacterConstant(argument, out var character))
                return character;

            var parsed = ParseInteger(argument, signed: true);
            if (!parsed.Negative)
                return (long)parsed.Magnitude;
            return parsed.Magnitude == 1UL << 63 ? long.MinValue : -(long)parsed.Magnitude;
        }

        private ulong ParseUnsigned(string argument)
        {
            if (TryParseCharacterConstant(argument, out var character))
                return (ulong)character;

            var parsed = ParseInteger(argument, signed: false);
            return parsed.Negative && !parsed.Overflow ? unchecked(0UL - parsed.Magnitude) : parsed.Magnitude;
        }

        private readonly record struct ParsedInteger(ulong Magnitude, bool Negative, bool Overflow);

        private ParsedInteger ParseInteger(string argument, bool signed)
        {
            var span = argument.AsSpan();
            var index = 0;
            while (index < span.Length && char.IsWhiteSpace(span[index]))
                index++;

            var negative = false;
            if (index < span.Length && span[index] is '+' or '-')
            {
                negative = span[index] == '-';
                index++;
            }

            var numberBase = 10;
            if (index + 2 <= span.Length && span[index] == '0')
            {
                var prefixBase = span[index + 1] switch
                {
                    'x' or 'X' => 16,
                    'b' or 'B' => 2,
                    _ => 0
                };
                if (prefixBase != 0 && index + 2 < span.Length &&
                    ShellEscapeDecoder.TryDigitValue(span[index + 2], prefixBase, out _))
                {
                    numberBase = prefixBase;
                    index += 2;
                }
                else
                    numberBase = 8;
            }

            // Keep scanning after saturation so an invalid suffix still takes precedence.
            var limit = !signed ? ulong.MaxValue : negative ? 1UL << 63 : (ulong)long.MaxValue;
            var radix = (ulong)numberBase;
            var value = 0UL;
            var overflow = false;
            var start = index;
            while (index < span.Length && ShellEscapeDecoder.TryDigitValue(span[index], numberBase, out var digit))
            {
                if (value > (limit - (ulong)digit) / radix)
                {
                    overflow = true;
                    value = limit;
                }
                else
                    value = value * radix + (ulong)digit;
                index++;
            }

            if (index == start || index != span.Length)
                AddConversionDiagnostic($"{argument}: invalid number");
            else if (overflow)
                AddConversionDiagnostic($"{argument}: Numerical result out of range");
            return new ParsedInteger(value, negative, overflow);
        }

        private static bool TryParseCharacterConstant(string argument, out long value)
        {
            value = 0;
            if (argument.Length == 0 || argument[0] is not ('\'' or '"'))
                return false;
            if (argument.Length == 1)
                return true;

            Rune.DecodeFromUtf16(argument.AsSpan(1), out var rune, out _);
            value = rune.Value;
            return true;
        }

        private static bool TryHexValue(char value, out int digit) => ShellEscapeDecoder.TryDigitValue(value, 16, out digit);
    }
}
