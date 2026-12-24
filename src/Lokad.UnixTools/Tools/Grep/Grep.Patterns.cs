using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Helpers;

namespace Lokad.UnixTools.Tools;

public sealed partial class Grep
{
    private sealed class PatternSet : IGrepRegex
    {
        public static PatternSet Empty { get; } = new(FixedStringSearchPlan.Empty, [], false, false, false);

        private readonly FixedStringSearchPlan _fixedSearchPlan;
        private readonly bool _wordMatch;
        private readonly bool _wholeLine;
        private readonly bool _ignoreCase;
        private readonly bool _hasNonAsciiPattern;
        private readonly IReadOnlyList<ReadOnlyMemory<byte>> _patterns = [];
        private UnicodeFixedMatcher? _unicodeMatcher;

        private PatternSet(FixedStringSearchPlan plan, IReadOnlyList<ReadOnlyMemory<byte>> patterns,
            bool ignoreCase, bool wordMatch, bool wholeLine)
        {
            _patterns = patterns;
            _ignoreCase = ignoreCase;
            _hasNonAsciiPattern = ignoreCase && patterns.Any(p => !System.Text.Ascii.IsValid(p.Span));
            _fixedSearchPlan = plan;
            _wordMatch = wordMatch;
            _wholeLine = wholeLine;
        }

        private PatternSet(IGrepRegex regex)
        {
            Regex = regex;
            _fixedSearchPlan = FixedStringSearchPlan.Empty;
        }

        public static PatternSetBuildResult Build(
            List<ReadOnlyMemory<byte>> patterns,
            GrepArgs args,
            IUnixSearchRegexEngine? engine,
            IMemoryBudget memoryBudget,
            CancellationToken cancellationToken)
        {
            DeduplicatePatterns(patterns, cancellationToken);

            static void DeduplicatePatterns(List<ReadOnlyMemory<byte>> source, CancellationToken cancellationToken)
            {
                if (source.Count < 2)
                {
                    return;
                }

                var seen = new HashSet<ReadOnlyMemory<byte>>(ByteMemoryComparer.Instance);
                var writeIndex = 0;
                for (var readIndex = 0; readIndex < source.Count; readIndex++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var pattern = source[readIndex];
                    if (!seen.Add(pattern))
                    {
                        continue;
                    }

                    source[writeIndex] = pattern;
                    writeIndex++;
                }

                source.RemoveRange(writeIndex, source.Count - writeIndex);
            }

            var needsOnlyMatchExtraction = args.HighlightLines || args.OnlyMatching
                && !args.InvertMatch
                && !args.CountOnly
                && !args.ListFilesOnly
                && !args.Quiet;
            if (patterns.Count == 0)
                return PatternSetBuildResult.FromPatternSet(Empty);
            if (args.UseFixedStrings)
            {
                var plan = new FixedStringSearchPlan(patterns, args.IgnoreCase, needsOnlyMatchExtraction, null, cancellationToken);
                return PatternSetBuildResult.FromPatternSet(new PatternSet(plan, patterns, args.IgnoreCase, args.WordMatch, args.WholeLine));
            }

            if (engine is null)
                return PatternSetBuildResult.FromError("grep: a regular expression engine is required\n"u8.ToArray());

            var syntax = args.UsePerlRegex ? GrepRegexSyntax.Perl :
                args.UseExtendedRegex ? GrepRegexSyntax.Extended : GrepRegexSyntax.Basic;
            var options = new GrepRegexOptions(syntax, args.IgnoreCase, args.WordMatch, args.WholeLine, needsOnlyMatchExtraction);
            return engine.TryCompileGrep(patterns, options, memoryBudget, cancellationToken, out var regex, out var error)
                ? PatternSetBuildResult.FromPatternSet(new PatternSet(regex))
                : PatternSetBuildResult.FromError(Utf8Text.Encode($"grep: {error}\n"));
        }

        private IGrepRegex? Regex { get; }

        public IGrepRegex Matcher => Regex ?? this;

        IGrepMatches IGrepRegex.FindMatches(ReadOnlyMemory<byte> record, CancellationToken cancellationToken) =>
            new OnlyMatchCursor(this, record, cancellationToken);

        // Cap the needle length to keep worst-case work linear. Longer patterns use the automaton.
        public ReadOnlyMemory<byte> Literal => !_ignoreCase && !_wholeLine && !_wordMatch &&
            _patterns.Count == 1 && _patterns[0].Length is > 0 and <= 32 ? _patterns[0] : default;

        public bool IsMatch(ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
        {
            if (Regex is not null)
                return Regex.IsMatch(content, cancellationToken);

            if (Literal is { IsEmpty: false } literal && content.Length <= DelimitedRecordReader.RawReadBufferSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return content.Span.IndexOf(literal.Span) >= 0;
            }

            if (NeedsUnicode(content))
            {
                using var matches = UnicodeMatches(content, cancellationToken);
                return matches.MoveNext() && (!_wholeLine || matches.Current.Length == content.Length);
            }

            return this != Empty && (_wholeLine
                ? _fixedSearchPlan.MatchesWholeLine(content.Span)
                : _fixedSearchPlan.Contains(content.Span, _wordMatch));
        }

        private bool NeedsUnicode(ReadOnlyMemory<byte> content) =>
            _hasNonAsciiPattern || (_ignoreCase || _wordMatch && !_wholeLine)
            && !System.Text.Ascii.IsValid(content.Span);

        private IEnumerator<MatchSpan> UnicodeMatches(ReadOnlyMemory<byte> content, CancellationToken token)
        {
            _unicodeMatcher ??= new UnicodeFixedMatcher(_patterns, _ignoreCase,
                _wordMatch && !_wholeLine ? LiteralBoundary.Word : LiteralBoundary.None,
                LiteralSyntax.Grep, token);
            return _unicodeMatcher.EnumerateMatches(
                content, token, static () => MatchStartLimit.Unbounded, null).GetEnumerator();
        }

        public void Dispose()
        {
            _unicodeMatcher?.Dispose();
            Regex?.Dispose();
        }

        public struct OnlyMatchCursor : IGrepMatches
        {
            private readonly IGrepMatches? _regexMatches;
            private readonly IEnumerator<MatchSpan>? _unicodeMatches;
            private bool _unicodePending;
            private FixedStringOnlyMatchCursor _fixedCursor;
            private readonly bool _usesFixedCursor;
            private ReadOnlyMemory<byte> _wholeLineMatch;
            private bool _wholeLinePending;

            internal OnlyMatchCursor(PatternSet patternSet, ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
            {
                if (patternSet == Empty)
                    return;
                if (patternSet.Regex is { } regex)
                {
                    _regexMatches = regex.FindMatches(content, cancellationToken);
                    IsMatch = _regexMatches.IsMatch;
                    return;
                }

                if (patternSet.NeedsUnicode(content))
                {
                    _unicodeMatches = patternSet.UnicodeMatches(content, cancellationToken);
                    try
                    {
                        IsMatch = _unicodeMatches.MoveNext()
                            && (!patternSet._wholeLine || _unicodeMatches.Current.Length == content.Length);
                        _unicodePending = IsMatch;
                        _wholeLineMatch = content;
                    }
                    catch
                    {
                        _unicodeMatches.Dispose();
                        throw;
                    }
                    return;
                }

                var line = content.Span;
                if (patternSet._wholeLine)
                {
                    if (patternSet._fixedSearchPlan.MatchesWholeLine(line))
                    {
                        IsMatch = true;
                        if (!line.IsEmpty)
                        {
                            _wholeLineMatch = content;
                            _wholeLinePending = true;
                        }
                    }

                    return;
                }

                _fixedCursor = new FixedStringOnlyMatchCursor(
                    content,
                    patternSet._fixedSearchPlan,
                    patternSet._wordMatch);
                _usesFixedCursor = true;
                IsMatch = _fixedCursor.IsMatch;
            }

            public bool IsMatch { get; }

            public bool TryGetNext(out ReadOnlyMemory<byte> match)
            {
                if (_regexMatches != null)
                    return _regexMatches.TryGetNext(out match);
                if (_unicodeMatches is not null && IsMatch)
                {
                    while (_unicodePending || _unicodeMatches.MoveNext())
                    {
                        _unicodePending = false;
                        var span = _unicodeMatches.Current;
                        if (span.Length == 0)
                            continue;
                        match = _wholeLineMatch.Slice(span.Start, span.Length);
                        return true;
                    }
                }
                if (_wholeLinePending)
                {
                    _wholeLinePending = false;
                    match = _wholeLineMatch;
                    return true;
                }
                if (_usesFixedCursor)
                    return _fixedCursor.TryGetNext(out match);
                match = default;
                return false;
            }

            public void Dispose()
            {
                _unicodeMatches?.Dispose();
                _regexMatches?.Dispose();
                if (_usesFixedCursor)
                    _fixedCursor.Dispose();
            }
        }

        public readonly struct PatternSetBuildResult
        {
            private PatternSetBuildResult(PatternSet patternSet, ReadOnlyMemory<byte> error, bool success)
            {
                PatternSet = patternSet;
                Error = error;
                Success = success;
            }

            public PatternSet PatternSet { get; }

            public ReadOnlyMemory<byte> Error { get; }

            public bool Success { get; }

            public static PatternSetBuildResult FromPatternSet(PatternSet patternSet) =>
                new(patternSet, ReadOnlyMemory<byte>.Empty, success: true);

            public static PatternSetBuildResult FromError(ReadOnlyMemory<byte> error) =>
                new(Empty, error, success: false);
        }
    }
}
