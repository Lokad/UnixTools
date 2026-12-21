using System;

namespace Lokad.UnixTools.Helpers;

internal static class ByteDisplay
{
    /// <summary>Writes a visible ASCII byte or its M- and caret notation into up to four bytes.</summary>
    internal static int WriteVisible(byte value, Span<byte> destination)
    {
        var count = 0;
        if (value >= 128)
        {
            destination[count++] = (byte)'M';
            destination[count++] = (byte)'-';
            value -= 128;
        }
        if (value is < 32 or 127)
        {
            destination[count++] = (byte)'^';
            value = value == 127 ? (byte)'?' : (byte)(value + 64);
        }
        destination[count++] = value;
        return count;
    }
}
