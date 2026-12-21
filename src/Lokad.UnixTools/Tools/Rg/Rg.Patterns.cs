using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tools.Rg;

public sealed partial class Rg
{
    private static bool IsRgName(string name) => name is "rg" || name.EndsWith("/rg");

    /// <summary>
    /// Stores rg search patterns in their active matching mode and exposes line matching and match extraction.
    /// </summary>
    private sealed partial class PatternSet : IDisposable
    {
        public static PatternSet Empty { get; } = new(
            Array.Empty<ReadOnlyMemory<byte>>(),
            null,
            ignoreCase: false,
            wordMatch: false);

        private readonly IReadOnlyList<ReadOnlyMemory<byte>> _patterns;
        private readonly IRgRegex? _regex;
        private readonly bool _fixedString;
        private readonly bool _ignoreCase;
        private readonly bool _wordMatch;
        private readonly bool _hasEmptyWordPattern;
        private readonly bool _hasNonAsciiPattern;
        private FixedStringSetMatcher? _fixedMatcher;
        private UnicodeFixedMatcher? _unicodeMatcher;

        public void Dispose()
        {
            _fixedMatcher?.Dispose();
            _unicodeMatcher?.Dispose();
            _regex?.Dispose();
        }

        private PatternSet(
            IReadOnlyList<ReadOnlyMemory<byte>> patterns,
            IRgRegex? regex,
            bool ignoreCase,
            bool wordMatch)
        {
            _patterns = patterns;
            _regex = regex;
            _fixedString = regex is null;
            _ignoreCase = ignoreCase;
            _wordMatch = wordMatch;
            _hasEmptyWordPattern = _fixedString && wordMatch && patterns.Any(pattern => pattern.IsEmpty);
            _hasNonAsciiPattern = patterns.Any(pattern => !Ascii.IsValid(pattern.Span));
        }

        public static PatternSetBuildResult Build(
            IReadOnlyList<ReadOnlyMemory<byte>> patterns,
            RgArgs args,
            IUnixSearchRegexEngine? engine,
            IMemoryBudget memoryBudget,
            CancellationToken cancellationToken)
        {
            for (var index = 0; index < patterns.Count; index++)
            {
                var remaining = patterns[index].Span;
                var offset = 0;
                while (!remaining.IsEmpty)
                {
                    if (Rune.DecodeFromUtf8(remaining, out _, out var consumed) != System.Buffers.OperationStatus.Done)
                        return PatternSetBuildResult.FromError(Utf8Text.Encode(
                            $"rg: pattern {index + 1}: found invalid UTF-8 in pattern at byte offset {offset}\n"));
                    offset += consumed;
                    remaining = remaining[consumed..];
                }
            }
            if (args.MaxMatches == 0)
                return PatternSetBuildResult.FromPatternSet(Empty);
            bool ShouldIgnoreCase()
            {
                if (args.IgnoreCase)
                    return true;

                if (args.SmartCase)
                {
                    foreach (var pattern in patterns)
                    {
                        foreach (var c in Encoding.UTF8.GetString(pattern.Span).EnumerateRunes())
                        {
                            if (Rune.IsUpper(c))
                                return false;
                        }
                    }

                    return true;
                }

                return false;
            }

            var ignoreCase = ShouldIgnoreCase();
            if (args.FixedString || patterns.Count == 0)
            {
                return PatternSetBuildResult.FromPatternSet(new PatternSet(
                        patterns,
                        null,
                        ignoreCase,
                        args.WordMatch)
                    {
                        MultilineCountsOccurrences = patterns.Any(pattern => pattern.Span.IndexOf((byte)'\n') >= 0),
                        PrintEmptyMultilineMatches = true
                    });
            }

            if (engine is null)
                return PatternSetBuildResult.FromError("rg: a regular expression engine is required\n"u8.ToArray());

            var options = new RgRegexOptions(args.UsePcre2, args.Multiline, args.Count && args.OnlyMatching,
                ignoreCase, args.WordMatch);
            if (!engine.TryCompileRg(patterns, options, memoryBudget, cancellationToken, out var regex, out var error))
                return PatternSetBuildResult.FromError(Utf8Text.Encode($"rg: {error}\n"));

            return PatternSetBuildResult.FromPatternSet(new PatternSet(
                patterns, regex, ignoreCase, args.WordMatch)
            {
                MultilineCountsOccurrences = regex.MultilineCountsOccurrences,
                PrintEmptyMultilineMatches = regex.PrintEmptyMultilineMatches
            });
        }

        private IRgRegex Regex => _regex ?? throw new InvalidOperationException("Expected a compiled regex.");

        public bool IsMatch(ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
        {
            if (_patterns.Count == 0)
                return false;

            var line = new ByteLine(content).Content;
            if (_fixedString && !NeedsUnicodeFixedMatcher(line))
                return GetFixedMatcher(cancellationToken).IsMatch(line, _wordMatch, out _, cancellationToken);
            var matched = false;
            VisitMatches(line, MatchTraversal.Occurrences, cancellationToken, MatchStartLimit.Unbounded, _ =>
            {
                matched = true;
                return MatchStartLimit.Stop;
            });
            return matched;
        }

        public IEnumerable<ReadOnlyMemory<byte>> EnumerateOnlyMatches(
            ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
        {
            var line = new ByteLine(content).Content;
            var spans = _fixedString
                ? EnumerateFixedMatches(line, cancellationToken, static () => MatchStartLimit.Unbounded)
                : Regex.EnumerateMatches(line, 0, MatchTraversal.Occurrences, cancellationToken, static () => MatchStartLimit.Unbounded);
            var seen = false;
            foreach (var span in spans)
            {
                // A final empty match is only printed when it is the sole match,
                // or the input included an LF removed for matching.
                if (span.Length == 0 && span.Start == content.Length && seen)
                    continue;
                if (span.Length == 0 && span.Start == content.Length && !seen)
                {
                    yield return line;
                    yield break;
                }
                seen = true;
                yield return line.Slice(span.Start, span.Length);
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
