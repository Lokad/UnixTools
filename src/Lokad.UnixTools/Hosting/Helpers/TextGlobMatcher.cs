using System;
using System.Buffers;
using System.Text;
using System.Threading;

namespace Lokad.UnixTools.Hosting.Helpers;

/// <summary>Matches text glob patterns with optional per-character quoting metadata.</summary>
/// <remarks>Text overloads retain UTF-16 code-unit matching; the byte overload matches UTF-8 characters. Callers own pathname policies.</remarks>
public static class TextGlobMatcher
{
    /// <summary>Matches a pattern with every metacharacter active, without allocating a mask.</summary>
    public static bool IsMatch(ReadOnlySpan<char> pattern, ReadOnlySpan<char> text)
    {
        var mask = default(GlobMaskSpan);
        return IsMatch(pattern, in mask, text);
    }

    /// <summary>
    /// Matches glob wildcards against text, supporting ?, *, and bracket expressions.
    /// </summary>
    public static bool IsMatch(ReadOnlySpan<char> pattern, in GlobMaskSpan mask, ReadOnlySpan<char> text)
    {
        var work = long.MaxValue;
        return MatchText(pattern, in mask, text, ref work, CancellationToken.None) == GlobMatchResult.Match;
    }

    /// <summary>Matches UTF-8 characters (or individual malformed bytes), returning the longest prefix in bytes.</summary>
    public static GlobMatchResult MatchUtf8(
        ReadOnlySpan<byte> pattern, in GlobMaskSpan mask, ReadOnlySpan<byte> text,
        bool requireEnd, ref long remainingSteps, CancellationToken cancellationToken, out int length) =>
        Match(new GlobInput(pattern), in mask, new GlobInput(text), requireEnd, matchSlash: true,
            ref remainingSteps, cancellationToken, out length);

    /// <summary>Matches a complete text value under a shared work limit and cancellation token.</summary>
    public static GlobMatchResult MatchText(
        ReadOnlySpan<char> pattern, in GlobMaskSpan mask, ReadOnlySpan<char> text,
        ref long remainingSteps, CancellationToken cancellationToken) =>
        Match(new GlobInput(pattern), in mask, new GlobInput(text), true, matchSlash: true,
            ref remainingSteps, cancellationToken, out _);

    internal static bool MatchFileName(ReadOnlySpan<byte> pattern, in GlobMaskSpan mask, ReadOnlySpan<byte> text,
        bool ignoreCase, bool matchSlash, CancellationToken token)
    {
        var work = long.MaxValue;
        return Match(new GlobInput(pattern, ignoreCase), in mask, new GlobInput(text), true, matchSlash,
            ref work, token, out _) == GlobMatchResult.Match;
    }

    private static GlobMatchResult Match(
        GlobInput pattern, in GlobMaskSpan mask, GlobInput text, bool requireEnd, bool matchSlash,
        ref long remainingSteps, CancellationToken cancellationToken, out int length)
    {
        length = -1;
        var p = 0;
        var t = 0;
        var star = -1;
        var match = 0;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (--remainingSteps < 0)
                return GlobMatchResult.LimitExceeded;
            if (p == pattern.Length && (!requireEnd || t == text.Length))
                length = t;
            if (t == text.Length)
                break;

            if (p < pattern.Length
                && mask[p] == GlobMask.Active
                && pattern[p] == '?' && (matchSlash || text[t] != '/'))
            {
                p++;
                t += text.Width(t);
                continue;
            }

            if (p < pattern.Length && mask[p] == GlobMask.Active && pattern[p] == '*')
            {
                star = p++;
                match = t;
                continue;
            }

            if (p < pattern.Length && mask[p] == GlobMask.Active && pattern[p] == '[' && (matchSlash || text[t] != '/'))
            {
                var bracketEnd = p;
                if (TryMatchBracket(pattern, in mask, ref bracketEnd, text[t], ref remainingSteps, cancellationToken))
                {
                    p = bracketEnd;
                    t += text.Width(t);
                    continue;
                }
                if (bracketEnd != p)
                {
                    if (!TryAdvanceStar(ref p, ref t, star, ref match, text, matchSlash))
                        break;
                    continue;
                }
            }

            if (p < pattern.Length && pattern.Equal(pattern[p], text[t]))
            {
                p += pattern.Width(p);
                t += text.Width(t);
                continue;
            }

            if (TryAdvanceStar(ref p, ref t, star, ref match, text, matchSlash))
                continue;

            break;
        }

        while (p < pattern.Length && mask[p] == GlobMask.Active && pattern[p] == '*')
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (--remainingSteps < 0)
                return GlobMatchResult.LimitExceeded;
            p++;
        }

        if (p == pattern.Length && (!requireEnd || t == text.Length))
            length = t;
        return remainingSteps < 0 ? GlobMatchResult.LimitExceeded
            : length >= 0 ? GlobMatchResult.Match : GlobMatchResult.NoMatch;

        static bool TryAdvanceStar(ref int p, ref int t, int star, ref int match, GlobInput text, bool matchSlash)
        {
            if (star < 0 || match == text.Length || !matchSlash && text[match] == '/')
                return false;

            p = star + 1;
            match += text.Width(match);
            t = match;
            return true;
        }

        // A valid but nonmatching class must not fall back to matching its opening bracket literally.
        static bool TryMatchBracket(GlobInput pattern, in GlobMaskSpan mask, ref int position, int value,
            ref long remainingSteps, CancellationToken token)
        {
            var start = position;
            position++;
            if (position >= pattern.Length)
            {
                position = start;
                return false;
            }

            var negate = false;
            if (mask[position] == GlobMask.Active && pattern[position] is '!' or '^')
            {
                negate = true;
                position++;
            }

            var matched = false;
            // A closing bracket is a literal member when it is first, including after negation.
            var firstMember = position;
            for (; position < pattern.Length
                   && (pattern[position] != ']' || mask[position] != GlobMask.Active || position == firstMember);)
            {
                if (--remainingSteps < 0)
                    return false;
                token.ThrowIfCancellationRequested();
                var current = pattern[position];
                if (current == '[' && mask[position] == GlobMask.Active &&
                    pattern.TryReadClass(ref position, value, out var inClass))
                {
                    matched |= inClass;
                    continue;
                }
                var next = position + pattern.Width(position);
                if (next + 1 < pattern.Length && pattern[next] == '-' && mask[next] == GlobMask.Active
                    && (pattern[next + 1] != ']' || mask[next + 1] != GlobMask.Active))
                {
                    if (pattern.InRange(value, current, pattern[next + 1]))
                    {
                        matched = true;
                    }

                    position = next + 1 + pattern.Width(next + 1);
                    continue;
                }

                if (pattern.Equal(current, value))
                {
                    matched = true;
                }
                position = next;
            }

            if (position >= pattern.Length || pattern[position] != ']')
            {
                position = start;
                return false;
            }

            position++;
            return negate ? !matched : matched;
        }
    }

    // Share the matching algorithm without allocating decoded copies or changing existing UTF-16 callers.
    private readonly ref struct GlobInput
    {
        private readonly ReadOnlySpan<char> _text;
        private readonly ReadOnlySpan<byte> _bytes;
        private readonly bool _utf8;
        private readonly bool _fileName;
        private readonly bool _ignoreCase;

        public GlobInput(ReadOnlySpan<char> text)
        {
            _text = text;
            _bytes = default;
            _utf8 = false;
        }

        public GlobInput(ReadOnlySpan<byte> bytes)
        {
            _bytes = bytes;
            _text = default;
            _utf8 = true;
        }

        public GlobInput(ReadOnlySpan<byte> bytes, bool ignoreCase) : this(bytes)
        {
            _fileName = true;
            _ignoreCase = ignoreCase;
        }

        public bool Equal(int left, int right) => left == right || _ignoreCase && Fold(left) == Fold(right);

        public bool InRange(int value, int start, int end) => _ignoreCase
            ? Fold(value) >= Fold(start) && Fold(value) <= Fold(end)
            : value >= start && value <= end;

        private static int Fold(int value) => value < 128 ? AsciiByte.ToLowerAscii((byte)value)
            : Rune.IsValid(value) ? Rune.ToLowerInvariant(new Rune(value)).Value : value;

        // Only the filename dialect treats POSIX classes as bracket members.
        // Case folding applies to literals and ranges, never to class membership.
        public bool TryReadClass(ref int index, int value, out bool matches)
        {
            matches = false;
            if (!_fileName || !_bytes[index..].StartsWith("[:"u8))
                return false;
            var suffix = _bytes[(index + 2)..];
            var end = suffix[..Math.Min(10, suffix.Length)].IndexOf(":]"u8);
            if (end < 0)
                return false;
            var name = suffix[..end];
            index += 4 + end;
            if (Rune.IsValid(value))
                matches = InClass(name, new Rune(value));
            return true;
        }

        private static bool InClass(ReadOnlySpan<byte> name, Rune rune)
        {
            var value = rune.Value;
            if (name.SequenceEqual("digit"u8)) return value is >= '0' and <= '9';
            if (name.SequenceEqual("xdigit"u8)) return value < 128 && char.IsAsciiHexDigit((char)value);
            if (name.SequenceEqual("lower"u8)) return Rune.IsLower(rune);
            if (name.SequenceEqual("upper"u8)) return Rune.IsUpper(rune);
            if (name.SequenceEqual("alpha"u8)) return Rune.IsLetter(rune) || value > 127 && Rune.IsDigit(rune);
            if (name.SequenceEqual("alnum"u8)) return Rune.IsLetterOrDigit(rune);
            if (name.SequenceEqual("cntrl"u8)) return Rune.IsControl(rune);
            var space = Rune.IsWhiteSpace(rune) && value is not (0x85 or 0xa0 or 0x2007 or 0x202f);
            if (name.SequenceEqual("space"u8)) return space;
            if (name.SequenceEqual("blank"u8)) return space && value is not ('\n' or '\r' or '\v' or '\f' or 0x2028 or 0x2029);
            var printable = !Rune.IsControl(rune) && value is not (0x2028 or 0x2029);
            if (name.SequenceEqual("print"u8)) return printable;
            if (name.SequenceEqual("graph"u8)) return printable && !space;
            return name.SequenceEqual("punct"u8) && printable && !space && !Rune.IsLetterOrDigit(rune);
        }

        public int Length => _utf8 ? _bytes.Length : _text.Length;
        public int Width(int index) => _utf8 ? Utf8Text.FirstCharacterLength(_bytes[index..]) : 1;
        public int this[int index] => !_utf8 ? _text[index]
            : Rune.DecodeFromUtf8(_bytes[index..], out var rune, out _) == OperationStatus.Done ? rune.Value
            : 0x110000 + _bytes[index]; // Invalid bytes must not alias Unicode replacement characters.
    }
}

public enum GlobMatchResult { NoMatch, Match, LimitExceeded }
