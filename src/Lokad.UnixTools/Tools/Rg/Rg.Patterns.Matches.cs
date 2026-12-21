using System;
using System.Collections.Generic;
using System.Threading;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tools.Rg;

public sealed partial class Rg
{
    private sealed partial class PatternSet
    {
        public bool MultilineCountsOccurrences { get; private init; }
        public bool UsesMultilineRegexSearch => !_fixedString && MultilineCountsOccurrences;
        public bool PrintEmptyMultilineMatches { get; private init; }

        private bool NeedsUnicodeFixedMatcher(ReadOnlyMemory<byte> content) =>
            _hasEmptyBoundedPattern || (_ignoreCase || _boundary == LiteralBoundary.Word)
                && (_hasNonAsciiPattern || !System.Text.Ascii.IsValid(content.Span));

        private FixedStringSetMatcher GetFixedMatcher(CancellationToken cancellationToken) =>
            _fixedMatcher ??= new FixedStringSetMatcher(_patterns, _ignoreCase, detectUnicodeFallback: false, cancellationToken);

        public void VisitMatches(
            ReadOnlyMemory<byte> content,
            MatchTraversal traversal,
            CancellationToken cancellationToken,
            MatchStartLimit limit,
            Func<MatchSpan, MatchStartLimit> visit)
        {
            if (!_fixedString)
            {
                VisitRegexMatches(content, 0, traversal, cancellationToken, limit, visit);
                return;
            }
            var currentLimit = limit;
            foreach (var span in EnumerateFixedMatches(content, cancellationToken, () => currentLimit))
            {
                currentLimit = visit(span);
                if (currentLimit.InclusiveOffset < 0)
                    break;
            }
        }

        private IEnumerable<MatchSpan> EnumerateFixedMatches(
            ReadOnlyMemory<byte> content, CancellationToken cancellationToken, Func<MatchStartLimit> getLimit)
        {
            var previousEnd = -1;
            if (NeedsUnicodeFixedMatcher(content))
            {
                _unicodeMatcher ??= new UnicodeFixedMatcher(_patterns, _ignoreCase, _boundary,
                    LiteralSyntax.Ripgrep, cancellationToken);
                foreach (var span in _unicodeMatcher.EnumerateMatches(content, cancellationToken, getLimit, ScanProgress))
                {
                    if (span.Length == 0 && span.Start == previousEnd)
                        continue;
                    previousEnd = span.Start + span.Length;
                    yield return span;
                }
                yield break;
            }
            var matcher = GetFixedMatcher(cancellationToken);
            matcher.BeginSearch(content, _boundary, includeTerminalEmpty: true, cancellationToken);
            while (matcher.TryFindNext(getLimit(), out var start, out var length))
            {
                if (length == 0 && start == previousEnd)
                    continue;
                previousEnd = start + length;
                yield return new MatchSpan(start, length);
            }
        }

        public void VisitRegexMatches(
            ReadOnlyMemory<byte> content, int searchStart, MatchTraversal traversal,
            CancellationToken cancellationToken, MatchStartLimit limit, Func<MatchSpan, MatchStartLimit> visit)
        {
            var currentLimit = limit;
            foreach (var span in Regex.EnumerateMatches(content, searchStart, traversal, cancellationToken, () => currentLimit))
            {
                currentLimit = visit(span);
                if (currentLimit.InclusiveOffset < 0)
                    break;
            }
        }

        public int CountMatches(ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
        {
            var trimmed = new ByteLine(content).Content;
            var count = 0;
            VisitMatches(trimmed, MatchTraversal.Occurrences, cancellationToken, MatchStartLimit.Unbounded, span =>
            {
                // On an unterminated line, ignore a redundant empty match at EOF.
                if (span.Length == 0 && span.Start == content.Length && count > 0)
                    return MatchStartLimit.Unbounded;
                count++;
                return MatchStartLimit.Unbounded;
            });
            return count;
        }
    }
}
