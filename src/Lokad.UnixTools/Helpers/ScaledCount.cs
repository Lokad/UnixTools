using System;

namespace Lokad.UnixTools.Helpers;

/// <summary>GNU decimal counts with an optional block, SI or binary multiplier.</summary>
internal static class ScaledCount
{
    // Slice limits beyond the host's maximum length still select all or none.
    // Split must represent the actual chunk boundary and rejects overflow.
    public static bool TryParse(ReadOnlySpan<char> text, bool saturate, out long count)
    {
        count = 0;
        var originalLength = text.Length;
        text = text.TrimStart(" \t\n\r\f\v");
        if (text.IsEmpty)
            return false;

        var start = text[0] == '+' ? 1 : 0;
        var index = start;
        while (index < text.Length && char.IsAsciiDigit(text[index]))
        {
            var digit = text[index++] - '0';
            if (count > (long.MaxValue - digit) / 10)
            {
                if (!saturate)
                    return false;
                count = long.MaxValue;
            }
            else
                count = count * 10 + digit;
        }
        if (index == start)
        {
            if (index != 0 || text.Length != originalLength)
                return false;
            count = 1;
        }
        if (index == text.Length)
            return true;

        var unit = text[index++];
        var exponent = "KMGTPEZYRQ".IndexOf(unit switch { 'k' => 'K', 'm' => 'M', _ => unit }) + 1;
        var factor = 1024;
        if (unit == 'b' && index == text.Length)
        {
            exponent = 1;
            factor = 512;
        }
        else if (exponent == 0)
            return false;
        else if (text[index..] is "B")
            factor = 1000;
        else if (text[index..] is not ("" or "iB"))
            return false;

        for (; exponent > 0; exponent--)
        {
            if (count > long.MaxValue / factor)
            {
                count = long.MaxValue;
                return saturate;
            }
            count *= factor;
        }
        return true;
    }
}
