using System;

namespace Lokad.UnixTools.Hosting.Helpers;

public static class AsciiByte
{
    /// <summary>ASCII word boundaries for byte-oriented fixed string searches.</summary>
    internal static bool IsWord(byte value) =>
        value is >= (byte)'0' and <= (byte)'9'
            or >= (byte)'A' and <= (byte)'Z'
            or >= (byte)'a' and <= (byte)'z'
            or (byte)'_';

    public static bool IsWhitespace(byte value) =>
        value is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\r';

    /// <summary>Matches the six whitespace bytes recognized by POSIX tools in the C locale.</summary>
    public static bool IsPosixWhitespace(byte value) =>
        IsWhitespace(value) || value is (byte)'\v' or (byte)'\f';

    /// <summary>GNU sort recognizes LF as a blank even in NUL-terminated records.</summary>
    public static bool IsSortBlank(byte value) =>
        value is (byte)' ' or (byte)'\t' or (byte)'\n';

    public static ReadOnlySpan<byte> TrimLeadingSortBlanks(ReadOnlySpan<byte> value)
    {
        var index = 0;
        while (index < value.Length && IsSortBlank(value[index]))
            index++;
        return value[index..];
    }

    public static byte ToLowerAscii(byte value)
    {
        return value is >= (byte)'A' and <= (byte)'Z'
            ? (byte)(value + 32)
            : value;
    }
}
