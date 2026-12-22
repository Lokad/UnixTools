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
    public static long GetBlockCount(long value, int blockSize) => GetBlockCount(value, (long)blockSize);

    internal static long GetBlockCount(long value, long blockSize)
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

    /// <summary>Writes a record count and its trailing separator into the supplied output buffer.</summary>
    internal static int WriteCountField(long count, int width, byte separator, Span<byte> destination)
    {
        var length = WritePaddedNumber(count, width, destination[..^1]);
        destination[length] = separator;
        return length + 1;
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

    internal static ReadOnlyMemory<byte> FormatScaledSize(long size, int unit, string suffixes)
    {
        if (size < unit)
            return FormatNumber(size);

        // Round up at the displayed precision. Carry over to the next unit when
        // rounding would print 1000k or 1024K. Decimal keeps integer inputs exact.
        decimal scaled = size;
        var suffix = -1;
        do
        {
            scaled /= unit;
            suffix++;
        } while (decimal.Ceiling(scaled) >= unit && suffix + 1 < suffixes.Length);

        var rounded = decimal.Ceiling(scaled * 10) / 10;
        return Utf8Text.Encode(rounded < 10
            ? FormattableString.Invariant($"{rounded:0.0}{suffixes[suffix]}")
            : FormattableString.Invariant($"{decimal.Ceiling(rounded):0}{suffixes[suffix]}"));
    }
}
