using System;
using System.Buffers;
using System.Text;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Helpers;

internal enum ListingStyle
{
    Literal, Escape, EscapeControls, Quote, Question, QuoteMaybe, Shell, ShellAlways, ShellEscape, ShellEscapeAlways, Locale
}

/// <summary>Formats path bytes for GNU-style diagnostic and listing output.</summary>
internal static class UnixPathFormatting
{
    /// <summary>Always quote a validated shell path for diagnostics and verbose operations.</summary>
    internal static string Quote(ReadOnlyMemory<byte> path) => Quote(Utf8Text.Decode(path));

    internal static string Quote(string text)
    {
        if (!text.Contains('\''))
            return $"'{text}'";
        if (!text.AsSpan().ContainsAny("\"\\$\u0060"))
            return $"\"{text}\"";
        return "'" + text.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
    }

    /// <summary>Quote a host path for stat %N, using shell escapes for nongraphic bytes.</summary>
    internal static string QuotePath(string path)
    {
        // The host already excludes C0 controls and DEL from names.
        if (path.AsSpan().IndexOfAnyInRange('\u0080', '\u009f') < 0)
            return Quote(path);

        var text = new StringBuilder();
        var escaping = false;
        Span<byte> octal = stackalloc byte[4];
        foreach (var rune in path.EnumerateRunes())
        {
            if (Rune.IsControl(rune))
            {
                if (!escaping)
                    text.Append(text.Length == 0 ? "$'" : "'$'");
                escaping = true;
                foreach (var value in Utf8Text.Encode(rune.ToString()).Span)
                {
                    if (EscapeLetter(value) is var letter and > 0)
                        text.Append('\\').Append((char)letter);
                    else
                    {
                        WriteOctalEscape(value, octal);
                        text.Append(Encoding.ASCII.GetString(octal));
                    }
                }
            }
            else
            {
                if (escaping || text.Length == 0)
                    text.Append(escaping ? "''" : "'");
                escaping = false;
                text.Append(rune.Value == '\'' ? "'\\''" : rune.ToString());
            }
        }
        return text.Append('\'').ToString();
    }

    public static int GetEscapedListingPathLength(ReadOnlySpan<byte> path) =>
        FormatListingPath(path, ListingStyle.Escape, default);

    public static void WriteEscapedListingPath(ReadOnlySpan<byte> path, Span<byte> destination) =>
        FormatListingPath(path, ListingStyle.Escape, destination);

    internal static ReadOnlyMemory<byte> ListingName(ReadOnlyMemory<byte> path, ListingStyle style, bool hideControls)
    {
        if (style == ListingStyle.Literal)
            return path;
        if (style is ListingStyle.Shell or ListingStyle.ShellAlways or ListingStyle.ShellEscape
            or ListingStyle.ShellEscapeAlways or ListingStyle.QuoteMaybe)
        {
            var text = Utf8Text.Decode(path);
            var control = text.AsSpan().ContainsAnyInRange('\0', '\u001f')
                || text.AsSpan().ContainsAnyInRange('\u007f', '\u009f');
            if (style == ListingStyle.QuoteMaybe)
            {
                if (!control && !text.Contains('"'))
                    return path;
                style = ListingStyle.Quote;
            }
            else
            {
                if (control && style is ListingStyle.ShellEscape or ListingStyle.ShellEscapeAlways)
                    return Utf8Text.Encode(QuotePath(text));
                if (style is ListingStyle.ShellAlways or ListingStyle.ShellEscapeAlways
                    || text.AsSpan().ContainsAny("\t\n\r")
                    || text is "{" or "}" || text.StartsWith('~') || text.StartsWith('#')
                    || text.AsSpan().IndexOfAny(" !\"$&'()*;<=>?[\\^`|") >= 0)
                    path = Utf8Text.Encode(Quote(text));
                if (!control || !hideControls)
                    return path;
                style = ListingStyle.Question;
            }
        }
        var result = new byte[FormatListingPath(path.Span, style, default)];
        FormatListingPath(path.Span, style, result);
        return result;
    }

    /// <summary>Measures the formatted path, also writing it when a destination is supplied.</summary>
    internal static int FormatListingPath(ReadOnlySpan<byte> path, ListingStyle style, Span<byte> destination)
    {
        if (style == ListingStyle.Literal)
        {
            if (!destination.IsEmpty)
                path.CopyTo(destination);
            return path.Length;
        }

        var quoted = style == ListingStyle.Quote;
        var offset = 0;
        if (quoted)
            Put(destination, ref offset, (byte)'"');
        if (style == ListingStyle.Locale)
            foreach (var part in "‘"u8)
                Put(destination, ref offset, part);
        while (!path.IsEmpty)
        {
            var value = path[0];
            var count = 1;
            var control = value < 32 || value == 127;
            if (value >= 128)
                control = Rune.DecodeFromUtf8(path, out var rune, out count) != OperationStatus.Done || Rune.IsControl(rune);

            if (style == ListingStyle.Question && control)
                Put(destination, ref offset, (byte)'?');
            else if (style != ListingStyle.Question &&
                (control || value == '\\' || quoted && value == '"' || style == ListingStyle.Escape && value == ' '))
            {
                var escaped = control ? EscapeLetter(value) : value;
                if (escaped != 0)
                {
                    Put(destination, ref offset, (byte)'\\');
                    Put(destination, ref offset, escaped);
                }
                else
                {
                    foreach (var part in path[..count])
                    {
                        if (!destination.IsEmpty)
                            WriteOctalEscape(part, destination[offset..]);
                        offset += 4;
                    }
                }
            }
            else
            {
                if (style == ListingStyle.Locale && path.StartsWith("’"u8))
                    Put(destination, ref offset, (byte)'\\');
                if (!destination.IsEmpty)
                    path[..count].CopyTo(destination[offset..]);
                offset += count;
            }
            path = path[count..];
        }
        if (quoted)
            Put(destination, ref offset, (byte)'"');
        if (style == ListingStyle.Locale)
            foreach (var part in "’"u8)
                Put(destination, ref offset, part);
        return offset;

        static void Put(Span<byte> output, ref int index, byte value)
        {
            if (!output.IsEmpty)
                output[index] = value;
            index++;
        }
    }

    private static byte EscapeLetter(byte value) => value switch
    {
        (byte)'\a' => (byte)'a',
        (byte)'\b' => (byte)'b',
        (byte)'\t' => (byte)'t',
        (byte)'\n' => (byte)'n',
        (byte)'\v' => (byte)'v',
        (byte)'\f' => (byte)'f',
        (byte)'\r' => (byte)'r',
        _ => 0
    };

    /// <summary>Writes a backslash and three octal digits into a destination of at least four bytes.</summary>
    public static void WriteOctalEscape(byte value, Span<byte> destination)
    {
        destination[0] = (byte)'\\';
        destination[1] = (byte)('0' + (value >> 6));
        destination[2] = (byte)('0' + (value >> 3 & 7));
        destination[3] = (byte)('0' + (value & 7));
    }
}
