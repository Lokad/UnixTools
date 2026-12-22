using System.Globalization;
using System.Text;

namespace Lokad.UnixTools.Helpers;

/// <summary>Shared deterministic display widths for UTF-8 text tools, independent of host locale.</summary>
internal static class TextDisplayWidth
{
    /// <summary>Horizontal blanks in the UTF-8 profile exclude nonbreaking spaces.</summary>
    public static bool IsBlank(Rune rune) => rune.Value == '\t' || (rune.Value is not (0xa0 or 0x2007 or 0x202f)
        && Rune.GetUnicodeCategory(rune) == UnicodeCategory.SpaceSeparator);

    public static int Measure(ReadOnlySpan<char> text)
    {
        var width = 0;
        foreach (var rune in text.EnumerateRunes())
            if (!Rune.IsControl(rune))
                width += GetWidth(rune);
        return width;
    }

    public static int Measure(ReadOnlySpan<byte> text)
    {
        var width = 0;
        while (!text.IsEmpty)
        {
            Rune.DecodeFromUtf8(text, out var rune, out var consumed);
            if (!Rune.IsControl(rune))
                width += GetWidth(rune);
            text = text[consumed..];
        }
        return width;
    }

    public static int GetWidth(Rune rune)
    {
        // In the GNU UTF-8 profile the soft hyphen occupies one column
        // despite being classified as a Unicode format character.
        if (rune.Value == 0xad)
            return 1;
        var category = Rune.GetUnicodeCategory(rune);
        if (category is UnicodeCategory.NonSpacingMark
            or UnicodeCategory.EnclosingMark
            or UnicodeCategory.Format)
        {
            return 0;
        }

        var value = rune.Value;
        return value >= 0x1100
               && (value <= 0x115F
                   || value is 0x2329 or 0x232A
                   || value is >= 0x2E80 and <= 0xA4CF and not 0x303F
                   || value is >= 0xAC00 and <= 0xD7A3
                   || value is >= 0xF900 and <= 0xFAFF
                   || value is >= 0xFE10 and <= 0xFE19
                   || value is >= 0xFE30 and <= 0xFE6F
                   || value is >= 0xFF00 and <= 0xFF60
                   || value is >= 0xFFE0 and <= 0xFFE6
                   || value is >= 0x1F300 and <= 0x1FAFF
                   || value is >= 0x20000 and <= 0x3FFFD)
            ? 2
            : 1;
    }
}
