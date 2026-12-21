using System;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Helpers;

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

    /// <summary>Gets the GNU-style escaped length of a listing path.</summary>
    public static int GetEscapedListingPathLength(ReadOnlySpan<byte> path)
    {
        var outputLength = path.Length;
        foreach (var value in path)
        {
            outputLength += value switch
            {
                (byte)' ' or (byte)'\\' or (byte)'\a' or (byte)'\b'
                    or (byte)'\t' or (byte)'\n' or (byte)'\v' or (byte)'\f' or (byte)'\r' => 1,
                < (byte)' ' or (byte)0x7F => 3,
                _ => 0
            };
        }

        return outputLength;
    }

    /// <summary>Writes a GNU-style escaped listing path into a sufficiently large destination.</summary>
    public static void WriteEscapedListingPath(ReadOnlySpan<byte> path, Span<byte> destination)
    {
        var offset = 0;
        foreach (var value in path)
        {
            switch (value)
            {
                case (byte)' ':
                    destination[offset++] = (byte)'\\';
                    destination[offset++] = (byte)' ';
                    break;
                case (byte)'\\':
                    destination[offset++] = (byte)'\\';
                    destination[offset++] = (byte)'\\';
                    break;
                case (byte)'\a':
                    destination[offset++] = (byte)'\\';
                    destination[offset++] = (byte)'a';
                    break;
                case (byte)'\b':
                    destination[offset++] = (byte)'\\';
                    destination[offset++] = (byte)'b';
                    break;
                case (byte)'\t':
                    destination[offset++] = (byte)'\\';
                    destination[offset++] = (byte)'t';
                    break;
                case (byte)'\n':
                    destination[offset++] = (byte)'\\';
                    destination[offset++] = (byte)'n';
                    break;
                case (byte)'\v':
                    destination[offset++] = (byte)'\\';
                    destination[offset++] = (byte)'v';
                    break;
                case (byte)'\f':
                    destination[offset++] = (byte)'\\';
                    destination[offset++] = (byte)'f';
                    break;
                case (byte)'\r':
                    destination[offset++] = (byte)'\\';
                    destination[offset++] = (byte)'r';
                    break;
                case < (byte)' ' or (byte)0x7F:
                    WriteOctalEscape(value, destination[offset..]);
                    offset += 4;
                    break;
                default:
                    destination[offset++] = value;
                    break;
            }
        }
    }

    /// <summary>Writes a backslash and three octal digits into a destination of at least four bytes.</summary>
    public static void WriteOctalEscape(byte value, Span<byte> destination)
    {
        destination[0] = (byte)'\\';
        destination[1] = (byte)('0' + (value >> 6));
        destination[2] = (byte)('0' + (value >> 3 & 7));
        destination[3] = (byte)('0' + (value & 7));
    }
}
