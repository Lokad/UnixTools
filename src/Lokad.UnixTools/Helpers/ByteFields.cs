using System;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Helpers;

/// <summary>Controls blank handling when no explicit separator is supplied.</summary>
internal enum ByteFieldWhitespace
{
    Blanks,
    /// <summary>Default join fields in NUL-terminated records also split at LF.</summary>
    BlanksAndLineFeed,
    /// <summary>An explicitly empty join separator treats the complete record as one field.</summary>
    WholeRecord,
    /// <summary>Sort fields include their leading space/tab/LF run.</summary>
    BlanksWithLeading
}

/// <summary>Enumerates byte-oriented fields without decoding or allocating substrings.</summary>
internal static class ByteFields
{
    public static bool TryGetField(
        ReadOnlySpan<byte> content,
        int fieldNumber,
        byte? separator,
        ByteFieldWhitespace whitespace,
        out int start,
        out int end)
    {
        if (fieldNumber <= 0)
        {
            start = 0;
            end = 0;
            return false;
        }

        start = 0;
        end = 0;
        var cursor = 0;
        for (var currentField = 1; currentField <= fieldNumber; currentField++)
        {
            if (!TryReadNext(content, separator, whitespace, ref cursor, out start, out end))
                return false;
        }

        return true;
    }

    public static bool TryReadNext(
        ReadOnlySpan<byte> content,
        byte? separator,
        ByteFieldWhitespace whitespace,
        ref int cursor,
        out int start,
        out int end)
    {
        if (whitespace == ByteFieldWhitespace.WholeRecord)
        {
            start = 0;
            end = content.Length;
            if (cursor < 0)
                return false;
            cursor = -1;
            return true;
        }

        if (separator is { } customSeparator)
        {
            if (cursor < 0)
            {
                start = 0;
                end = 0;
                return false;
            }

            start = cursor;
            var relativeEnd = content[cursor..].IndexOf(customSeparator);
            end = relativeEnd < 0 ? content.Length : cursor + relativeEnd;
            cursor = relativeEnd < 0 ? -1 : end + 1;
            return true;
        }

        var leadingStart = cursor;
        while (cursor < content.Length && IsSeparator(content[cursor]))
            cursor++;
        if (cursor >= content.Length
            && (whitespace != ByteFieldWhitespace.BlanksWithLeading || cursor == leadingStart))
        {
            start = 0;
            end = 0;
            return false;
        }

        start = whitespace == ByteFieldWhitespace.BlanksWithLeading ? leadingStart : cursor;
        var separatorOffset = whitespace is ByteFieldWhitespace.BlanksWithLeading or ByteFieldWhitespace.BlanksAndLineFeed
            ? content[cursor..].IndexOfAny((byte)' ', (byte)'\t', (byte)'\n')
            : content[cursor..].IndexOfAny((byte)' ', (byte)'\t');
        end = cursor = separatorOffset < 0 ? content.Length : cursor + separatorOffset;
        return true;

        bool IsSeparator(byte value) => whitespace is ByteFieldWhitespace.BlanksWithLeading or ByteFieldWhitespace.BlanksAndLineFeed
            ? AsciiByte.IsSortBlank(value)
            : value is (byte)' ' or (byte)'\t';
    }
}
