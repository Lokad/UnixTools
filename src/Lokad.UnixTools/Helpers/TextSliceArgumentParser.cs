using System;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Helpers;

/// <summary>Reads the count syntax shared by head and tail.</summary>
internal static class TextSliceArgumentParser
{
    /// <summary>
    /// Reads a complete shorthand count or the attached/separate value of -n or -c.
    /// The caller validates the text according to its signed-count semantics.
    /// </summary>
    /// <remarks>
    /// On failure, error contains a decoding or copy-budget diagnostic, or is empty
    /// when the caller should report a missing option value.
    /// </remarks>
    public static bool TryReadCountText(
        CommandInvocation invocation,
        CommandLineOptionParser parser,
        byte option,
        out string text,
        out ReadOnlyMemory<byte> error)
    {
        text = string.Empty;
        error = ReadOnlyMemory<byte>.Empty;
        var compact = option is >= (byte)'0' and <= (byte)'9';
        var hasRemainder = parser.TryReadShortGroupRemainder(out var value);
        if (!compact && !hasRemainder && !parser.TryReadRaw(out value))
            return false;

        if (!invocation.TryDecodeArgument(value, out text, out error))
            return false;

        if (compact)
        {
            if (!invocation.TryChargeArgumentCopies((long)text.Length + 1, out error))
            {
                text = string.Empty;
                return false;
            }

            text = string.Concat([(char)option], text.AsSpan());
        }
        return true;
    }
}
