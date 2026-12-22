using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

/// <summary>Decode one escaped byte, starting on the character following the backslash.</summary>
internal static class SedByteEscape
{
    internal static byte Decode(string source, ref int index)
    {
        return (byte)(source[index] switch
        {
            'a' => '\a', 'f' => '\f', 'n' => '\n', 'r' => '\r', 't' => '\t', 'v' => '\v',
            'c' => index + 1 < source.Length ? Control(source[++index]) : '\\',
            'x' => Number(ref index, 16, 2),
            'd' => Number(ref index, 10, 3),
            'o' => Number(ref index, 8, 3),
            _ => source[index]
        });

        static int Control(char c) => (c is >= 'a' and <= 'z' ? c - 32 : c) ^ 64;

        int Number(ref int index, int radix, int maxDigits)
        {
            var start = index;
            var value = 0;
            while (index - start < maxDigits && index + 1 < source.Length
                   && ShellEscapeDecoder.TryDigitValue(source[index + 1], radix, out var digit))
            {
                value = value * radix + digit;
                index++;
            }
            return index == start ? source[start] : value & 255;
        }
    }
}
