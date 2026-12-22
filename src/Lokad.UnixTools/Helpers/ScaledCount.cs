using System;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Helpers;

/// <summary>GNU decimal counts with an optional block, SI or binary multiplier.</summary>
internal static class ScaledCount
{
    private enum Syntax { Count, Comparison, DiskUsage }

    // Slice limits beyond the host's maximum length still select all or none.
    // Split must represent the actual chunk boundary and rejects overflow.
    public static bool TryParse(ReadOnlySpan<char> text, bool saturate, out long count) =>
        TryParse(text, saturate, Syntax.Count, out count);

    /// <summary>Diffutils recognizes base prefixes and has a narrower set of units.</summary>
    public static bool TryParseComparisonSize(ReadOnlySpan<char> text, out long count) =>
        TryParse(text, saturate: true, Syntax.Comparison, out count);

    public static bool TryParseDiskSize(ReadOnlySpan<char> text, out long count) =>
        TryParse(text, saturate: false, Syntax.DiskUsage, out count);

    private static bool TryParse(ReadOnlySpan<char> text, bool saturate, Syntax syntax, out long count)
    {
        count = 0;
        var originalLength = text.Length;
        text = text.TrimStart(" \t\n\r\f\v");
        if (text.IsEmpty)
            return false;

        var start = text[0] == '+' ? 1 : 0;
        var radix = 10;
        if (syntax != Syntax.Count && start < text.Length && text[start] == '0')
        {
            radix = 8;
            if (start + 1 < text.Length && text[start + 1] is 'x' or 'X' or 'b' or 'B')
            {
                radix = text[start + 1] is 'x' or 'X' ? 16 : 2;
                start += 2;
            }
        }
        var index = start;
        while (index < text.Length && ShellEscapeDecoder.TryDigitValue(text[index], radix, out var digit))
        {
            index++;
            if (count > (long.MaxValue - digit) / radix)
            {
                if (!saturate)
                    return false;
                count = long.MaxValue;
            }
            else
                count = count * radix + digit;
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
        if (syntax == Syntax.Comparison && unit is 'b' or 'm' or 'R' or 'Q'
            || syntax == Syntax.DiskUsage && unit == 'b')
            return false;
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
