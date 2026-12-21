using System;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

/// <summary>
/// Provides byte-oriented fixed-string matching shared by grep and rg.
/// </summary>
/// <remarks>
/// The helper keeps only the common contract: ASCII case folding, whole-word
/// checks, empty-pattern behavior, and span-based search. Tool-specific pattern
/// compilation, diagnostics, and output policies stay with each command.
/// </remarks>
internal static class FixedStringMatcher
{
    public static bool Contains(
        ReadOnlySpan<byte> line,
        ReadOnlySpan<byte> pattern,
        bool ignoreCase,
        bool wordMatch)
    {
        if (pattern.Length == 0)
        {
            return true;
        }

        if (!wordMatch)
        {
            return IndexOf(line, pattern, ignoreCase) >= 0;
        }

        var offset = 0;
        while (true)
        {
            var index = IndexOf(line[offset..], pattern, ignoreCase);
            if (index < 0)
            {
                return false;
            }

            var matchStart = offset + index;
            var matchEnd = matchStart + pattern.Length;
            var leftBoundary = matchStart == 0 || !IsWordByte(line[matchStart - 1]);
            var rightBoundary = matchEnd == line.Length || !IsWordByte(line[matchEnd]);
            if (leftBoundary && rightBoundary)
            {
                return true;
            }

            offset = matchStart + 1;
        }
    }

    /// <summary>
    /// Finds the first occurrence of a pattern in a line with optional ASCII case folding.
    /// </summary>
    public static int IndexOf(ReadOnlySpan<byte> line, ReadOnlySpan<byte> pattern, bool ignoreCase)
    {
        if (pattern.Length > line.Length)
        {
            return -1;
        }

        for (var start = 0; start <= line.Length - pattern.Length; start++)
        {
            var matched = true;
            for (var index = 0; index < pattern.Length; index++)
            {
                var left = line[start + index];
                var right = pattern[index];
                if (ignoreCase)
                {
                    left = AsciiByte.ToLowerAscii(left);
                    right = AsciiByte.ToLowerAscii(right);
                }

                if (left != right)
                {
                    matched = false;
                    break;
                }
            }

            if (matched)
            {
                return start;
            }
        }

        return -1;
    }

    public static bool IsWordByte(byte value) =>
        value is >= (byte)'0' and <= (byte)'9'
            or >= (byte)'A' and <= (byte)'Z'
            or >= (byte)'a' and <= (byte)'z'
            or (byte)'_';
}
