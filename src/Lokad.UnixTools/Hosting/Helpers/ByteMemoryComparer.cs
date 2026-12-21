using System;
using System.Collections.Generic;

namespace Lokad.UnixTools.Hosting.Helpers;

/// <summary>
/// Compares <see cref="ReadOnlyMemory{Byte}"/> values by byte content rather than reference identity.
/// </summary>
public sealed class ByteMemoryComparer :
    IEqualityComparer<ReadOnlyMemory<byte>>
{
    public static ByteMemoryComparer Instance { get; } = new();

    public bool Equals(ReadOnlyMemory<byte> x, ReadOnlyMemory<byte> y) => x.Span.SequenceEqual(y.Span);

    public int GetHashCode(ReadOnlyMemory<byte> value)
    {
        var hash = new HashCode();
        foreach (var b in value.Span)
            hash.Add(b);

        return hash.ToHashCode();
    }

    internal static int CompareAsciiIgnoreCase(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
    {
        for (var index = 0; index < Math.Min(left.Length, right.Length); index++)
        {
            var difference = AsciiByte.ToLowerAscii(left[index]) - AsciiByte.ToLowerAscii(right[index]);
            if (difference != 0)
                return difference;
        }
        return left.Length.CompareTo(right.Length);
    }

    public static int Compare(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
        => left.SequenceCompareTo(right);
}
