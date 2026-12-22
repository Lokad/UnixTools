using System;
using System.Collections.Generic;
using System.Threading;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tools;

public sealed partial class Expr
{
    private const int Primary = 7;
    private const int Comparison = 3;

    private enum Op
    {
        None, Or, And, Equal, NotEqual, Less, LessOrEqual, Greater, GreaterOrEqual,
        Add, Subtract, Multiply, Divide, Modulo, Match
    }

    private static (Op Operation, int Precedence) BinaryOperator(ReadOnlySpan<byte> token) => token switch
    {
        [(byte)'|'] => (Op.Or, 1),
        [(byte)'&'] => (Op.And, 2),
        [(byte)'='] or [(byte)'=', (byte)'='] => (Op.Equal, Comparison),
        [(byte)'!', (byte)'='] => (Op.NotEqual, Comparison),
        [(byte)'<'] => (Op.Less, Comparison),
        [(byte)'<', (byte)'='] => (Op.LessOrEqual, Comparison),
        [(byte)'>'] => (Op.Greater, Comparison),
        [(byte)'>', (byte)'='] => (Op.GreaterOrEqual, Comparison),
        [(byte)'+'] => (Op.Add, 4),
        [(byte)'-'] => (Op.Subtract, 4),
        [(byte)'*'] => (Op.Multiply, 5),
        [(byte)'/'] => (Op.Divide, 5),
        [(byte)'%'] => (Op.Modulo, 5),
        [(byte)':'] => (Op.Match, 6),
        _ => (Op.None, -1)
    };

    // Comparing decimal operands needs only their sign and significant digits, even
    // when the spelling would overflow the arithmetic evaluator.
    private static int Compare(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
    {
        if (!TryDigits(left, out var a, out var negativeA) || !TryDigits(right, out var b, out var negativeB))
            return left.SequenceCompareTo(right);
        if (negativeA != negativeB)
            return negativeA ? -1 : 1;
        var order = a.Length == b.Length ? a.SequenceCompareTo(b) : a.Length.CompareTo(b.Length);
        return negativeA ? -order : order;

        static bool TryDigits(ReadOnlySpan<byte> text, out ReadOnlySpan<byte> digits, out bool negative)
        {
            negative = text.StartsWith("-"u8);
            digits = negative ? text[1..] : text;
            if (digits.IsEmpty || digits.ContainsAnyExceptInRange((byte)'0', (byte)'9'))
                return false;
            digits = digits.TrimStart((byte)'0');
            negative &= !digits.IsEmpty;
            return true;
        }
    }

    private static int CharacterCount(ReadOnlySpan<byte> text, CancellationToken token)
    {
        var count = 0;
        while (!text.IsEmpty)
        {
            if ((count++ & 0x3fff) == 0)
                token.ThrowIfCancellationRequested();
            text = text[Utf8Text.FirstCharacterLength(text)..];
        }
        return count;
    }

    private static Value Substring(ReadOnlyMemory<byte> text, Value start, Value length, CancellationToken token)
    {
        var position = PositiveCount(start);
        var count = PositiveCount(length);
        if (position == 0 || count == 0)
            return new Value(ReadOnlyMemory<byte>.Empty);

        var offset = Advance(0, position - 1);
        return new Value(text[offset..Advance(offset, count)]);

        int Advance(int index, int characters)
        {
            while (characters-- > 0 && index < text.Length)
            {
                if ((characters & 0x3fff) == 0)
                    token.ThrowIfCancellationRequested();
                index += Utf8Text.FirstCharacterLength(text.Span[index..]);
            }
            return index;
        }

        static int PositiveCount(Value value)
        {
            if (value.TryGetNumber(out var n))
                return (int)Math.Clamp(n, 0, int.MaxValue);
            // Any positive overflow exceeds even the largest addressable operand.
            var digits = value.Bytes.Span;
            return !digits.IsEmpty && !digits.ContainsAnyExceptInRange((byte)'0', (byte)'9') ? int.MaxValue : 0;
        }
    }

    private static int CharacterIndex(ReadOnlySpan<byte> text, ReadOnlySpan<byte> characters,
        IMemoryBudget budget, CancellationToken token)
    {
        if (text.IsEmpty || characters.IsEmpty)
            return 0;
        using var capacity = new MemoryCapacity(budget, 128);
        var set = new HashSet<uint>();
        var index = 0;
        while (!characters.IsEmpty)
        {
            if ((index++ & 0x3fff) == 0)
                token.ThrowIfCancellationRequested();
            var character = Next(ref characters);
            if (!set.Contains(character))
            {
                capacity.Grow(64);
                set.Add(character);
            }
        }
        index = 0;
        while (!text.IsEmpty)
        {
            if ((index++ & 0x3fff) == 0)
                token.ThrowIfCancellationRequested();
            if (set.Contains(Next(ref text)))
                return index;
        }
        return 0;

        // A UTF-8 scalar occupies at most four bytes. Malformed bytes are individual
        // characters and must not collapse into the same replacement character.
        static uint Next(ref ReadOnlySpan<byte> bytes)
        {
            var length = Utf8Text.FirstCharacterLength(bytes);
            uint key = 0;
            foreach (var b in bytes[..length])
                key = key << 8 | b;
            bytes = bytes[length..];
            return key;
        }
    }
}
