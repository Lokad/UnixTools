using System;

namespace Lokad.UnixTools.Hosting.Helpers;

/// <summary>
/// Formats numeric values as UTF-8 byte sequences for tool output.
/// </summary>
public static class NumberFormatting
{
    private static readonly ReadOnlyMemory<byte> Zero = Utf8Text.Encode("0");

    /// <summary>
    /// Gets the number of fixed-size blocks required to contain a non-negative value.
    /// </summary>
    public static long GetBlockCount(long value, int blockSize)
    {
        if (value < 0)
            throw new ArgumentOutOfRangeException(nameof(value));

        if (blockSize <= 0)
            throw new ArgumentOutOfRangeException(nameof(blockSize));

        return value / blockSize + (value % blockSize == 0 ? 0 : 1);
    }

    /// <summary>
    /// Formats a signed integer value using ASCII digits.
    /// </summary>
    public static ReadOnlyMemory<byte> FormatNumber(long value)
    {
        if (value == 0) return Zero;

        Span<byte> buffer = stackalloc byte[20];
        var length = WritePaddedNumber(value, 0, buffer);
        return buffer[..length].ToArray();
    }

    /// <summary>Writes an invariant, right-aligned decimal field without truncating wide counts.</summary>
    internal static int WritePaddedNumber(Int128 value, int width, Span<byte> destination)
    {
        if (!value.TryFormat(destination, out var length, provider: System.Globalization.CultureInfo.InvariantCulture)
            || width > destination.Length)
            throw new ArgumentException("Expected space for a padded number.", nameof(destination));
        if (length >= width)
            return length;
        destination[..length].CopyTo(destination[(width - length)..]);
        destination[..(width - length)].Fill((byte)' ');
        return width;
    }

    /// <summary>
    /// Formats byte counts into human-friendly units (K, M, G).
    /// </summary>
    public static ReadOnlyMemory<byte> FormatHumanSize(long bytes)
    {
        var suffix = ReadOnlyMemory<byte>.Empty;
        var value = bytes;

        switch (bytes)
        {
            case >= 1024L * 1024L * 1024L:
                value = bytes / (1024L * 1024L * 1024L);
                suffix = Utf8Text.Encode("G");
                break;
            case >= 1024L * 1024L:
                value = bytes / (1024L * 1024L);
                suffix = Utf8Text.Encode("M");
                break;
            case >= 1024L:
                value = bytes / 1024L;
                suffix = Utf8Text.Encode("K");
                break;
        }

        var number = FormatNumber(value);
        if (suffix.IsEmpty)
            return number;

        var buffer = new byte[number.Length + suffix.Length];
        number.CopyTo(buffer.AsMemory());
        suffix.CopyTo(buffer.AsMemory(number.Length));
        return buffer;
    }
}
