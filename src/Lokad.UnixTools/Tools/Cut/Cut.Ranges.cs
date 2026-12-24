using System;
using System.Collections.Generic;

namespace Lokad.UnixTools.Tools;

public sealed partial class Cut
{
    private readonly record struct CutSpan(int Start, int Length)
    {
        public int EndExclusive => Start + Length;
    }

    private readonly record struct CutRange(int First, int Last);

    private sealed class CutRangeList
    {
        public static readonly CutRangeList Empty = new([], false);

        private readonly IReadOnlyList<CutRange> _ranges;

        public bool HasOpenEnd { get; }

        private CutRangeList(IReadOnlyList<CutRange> ranges, bool hasOpenEnd)
        {
            _ranges = ranges;
            HasOpenEnd = hasOpenEnd;
        }

        public IEnumerable<CutSpan> GetSpans(bool complement)
        {
            var next = 0;
            foreach (var range in _ranges)
            {
                var start = range.First - 1;
                var end = range.Last;
                if (complement)
                {
                    if (start > next)
                        yield return new CutSpan(next, start - next);
                }
                else
                    yield return new CutSpan(start, end - start);

                next = end;
            }

            if (complement && next < int.MaxValue)
                yield return new CutSpan(next, int.MaxValue - next);
        }

        public static bool TryParse(string text, out CutRangeList ranges)
        {
            ranges = Empty;
            if (string.IsNullOrEmpty(text))
                return false;

            var parsed = new List<CutRange>();
            var hasOpenEnd = false;
            var start = 0;
            while (start <= text.Length)
            {
                var comma = text.IndexOf(',', start);
                var end = comma < 0 ? text.Length : comma;
                if (!TryParseRange(text[start..end], out var range))
                    return false;

                hasOpenEnd |= text[end - 1] == '-';
                parsed.Add(range);
                if (comma < 0)
                    break;
                start = comma + 1;
            }

            parsed.Sort(static (left, right) =>
            {
                var firstComparison = left.First.CompareTo(right.First);
                return firstComparison != 0 ? firstComparison : left.Last.CompareTo(right.Last);
            });

            ranges = new CutRangeList(MergeOverlapping(parsed), hasOpenEnd);
            return true;

            static bool TryParseRange(string text, out CutRange range)
            {
                range = default;
                if (text.Length == 0)
                    return false;

                var dash = text.IndexOf('-');
                if (dash < 0)
                    return TryParsePositiveInt(text, out var value) && AssignRange(value, value, out range);
                if (text.IndexOf('-', dash + 1) >= 0)
                    return false;
                if (dash == 0)
                    return TryParsePositiveInt(text[1..], out var upper) && AssignRange(1, upper, out range);
                if (!TryParsePositiveInt(text[..dash], out var lower))
                    return false;
                if (dash == text.Length - 1)
                    return AssignRange(lower, int.MaxValue, out range);

                return TryParsePositiveInt(text[(dash + 1)..], out var parsedUpper)
                       && lower <= parsedUpper
                       && AssignRange(lower, parsedUpper, out range);

                static bool AssignRange(int first, int last, out CutRange range)
                {
                    range = new CutRange(first, last);
                    return true;
                }

                static bool TryParsePositiveInt(string text, out int value)
                {
                    value = 0;
                    if (text.Length == 0)
                        return false;

                    long parsed = 0;
                    foreach (var character in text)
                    {
                        if (character is < '0' or > '9')
                            return false;

                        parsed = parsed * 10 + character - '0';
                        if (parsed > int.MaxValue)
                            return false;
                    }

                    if (parsed <= 0)
                        return false;

                    value = (int)parsed;
                    return true;
                }
            }

            static IReadOnlyList<CutRange> MergeOverlapping(IReadOnlyList<CutRange> sourceRanges)
            {
                var merged = new List<CutRange>();
                foreach (var range in sourceRanges)
                {
                    if (merged.Count == 0)
                    {
                        merged.Add(range);
                        continue;
                    }

                    var previous = merged[^1];
                    if (range.First <= previous.Last)
                    {
                        merged[^1] = new CutRange(previous.First, Math.Max(previous.Last, range.Last));
                        continue;
                    }

                    merged.Add(range);
                }

                return merged;
            }
        }
    }
}
