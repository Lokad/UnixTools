using System;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Helpers;

/// <summary>GNU version order on arbitrary byte strings, before any whole-line tie break.</summary>
internal static class VersionOrder
{
    internal static int Compare(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right, bool foldCase)
    {
        var category = Category(left).CompareTo(Category(right));
        if (category != 0)
            return category;

        // Compare package names without trailing extensions first. If those compare
        // equal, use the complete names, including the extensions, to break the tie.
        var leftLength = PrefixLength(left);
        var rightLength = PrefixLength(right);
        if (leftLength != left.Length || rightLength != right.Length)
        {
            var result = CompareParts(left[..leftLength], right[..rightLength], foldCase);
            if (result != 0)
                return result;
        }
        return CompareParts(left, right, foldCase);

        static int Category(ReadOnlySpan<byte> name)
        {
            if (name.IsEmpty) return 0;
            if (name[0] != (byte)'.') return 4;
            if (name.Length == 1) return 1;
            return name.SequenceEqual(".."u8) ? 2 : 3;
        }

        static int PrefixLength(ReadOnlySpan<byte> name)
        {
            var end = name.Length;
            while (end > 1)
            {
                var start = end;
                while (start > 0 && (IsLetter(name[start - 1]) || Integers.IsDigit(name[start - 1])
                    || name[start - 1] == (byte)'~'))
                    start--;
                if (start < 2 || start == end || name[start - 1] != (byte)'.' || Integers.IsDigit(name[start]))
                    break;
                end = start - 1;
            }
            return end;
        }
    }

    private static int CompareParts(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right, bool foldCase)
    {
        while (!left.IsEmpty || !right.IsEmpty)
        {
            if ((!left.IsEmpty && !Integers.IsDigit(left[0])) || (!right.IsEmpty && !Integers.IsDigit(right[0])))
            {
                var result = Rank(left, foldCase).CompareTo(Rank(right, foldCase));
                if (result != 0)
                    return result;
                left = left[1..];
                right = right[1..];
                continue;
            }

            // Digit runs have arbitrary precision. Leading zeros, including an
            // all-zero run at the end of one name, do not affect equivalence.
            var a = ConsumeNumber(ref left);
            var b = ConsumeNumber(ref right);
            var comparison = a.Length.CompareTo(b.Length);
            if (comparison == 0)
                comparison = a.SequenceCompareTo(b);
            if (comparison != 0)
                return comparison;
        }
        return 0;

        static ReadOnlySpan<byte> ConsumeNumber(ref ReadOnlySpan<byte> value)
        {
            var length = 0;
            while (length < value.Length && Integers.IsDigit(value[length]))
                length++;
            var digits = value[..length].TrimStart((byte)'0');
            value = value[length..];
            return digits;
        }

        static int Rank(ReadOnlySpan<byte> value, bool foldCase)
        {
            if (value.IsEmpty) return -1;
            var b = value[0];
            if (b == (byte)'~') return -2;
            if (Integers.IsDigit(b)) return 0;
            if (!IsLetter(b)) return 256 + b;
            return foldCase && b is >= (byte)'a' and <= (byte)'z' ? b - 32 : b;
        }
    }

    private static bool IsLetter(byte value) => value is >= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z';
}
