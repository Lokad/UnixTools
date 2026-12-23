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
            LiteralBoundary.None);

        private readonly IReadOnlyList<ReadOnlyMemory<byte>> _patterns;
        private readonly IRgRegex? _regex;
        private readonly bool _fixedString;
        private readonly bool _ignoreCase;
        private readonly LiteralBoundary _boundary;
        private byte Terminator { get; init; } = (byte)'\n';

        private readonly bool _hasEmptyBoundedPattern;
        private readonly bool _hasNonAsciiPattern;
        private bool Crlf { get; init; }

        private ReadOnlyMemory<byte> TrimRecord(ReadOnlyMemory<byte> raw)
        {
            if (!raw.IsEmpty && raw.Span[^1] == Terminator)
                raw = raw[..^1];
            return Crlf && !raw.IsEmpty && raw.Span[^1] == '\r' ? raw[..^1] : raw;
        }

        private FixedStringSetMatcher? _fixedMatcher;
        private UnicodeFixedMatcher? _unicodeMatcher;
        private Action<int>? ScanProgress { get; init; }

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
            LiteralBoundary boundary)
        {
            _patterns = patterns;
            _regex = regex;
            _fixedString = regex is null;
            _ignoreCase = ignoreCase;
            _boundary = boundary;
            _hasEmptyBoundedPattern = _fixedString && boundary != LiteralBoundary.None && patterns.Any(pattern => pattern.IsEmpty);
            _hasNonAsciiPattern = patterns.Any(pattern => !Ascii.IsValid(pattern.Span));
        }

        public static PatternSetBuildResult Build(
            IReadOnlyList<ReadOnlyMemory<byte>> patterns,
            RgArgs args,
            IUnixSearchRegexEngine? engine,
            IMemoryBudget memoryBudget,
            Action<int>? scanProgress,
            CancellationToken cancellationToken)
        {
            var checkTerminator = args.FixedString && args.MaxMatches != 0 && !args.Multiline && !args.UsePcre2;
            var terminator = args.NullData ? (byte)0 : (byte)'\n';
            var hasUpperCase = false;
            for (var index = 0; index < patterns.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var remaining = patterns[index].Span;
                if (checkTerminator && (remaining.Contains(terminator) || args.Crlf && remaining.Contains((byte)'\r')))
                    return PatternSetBuildResult.FromError(
                        "rg: a literal record terminator is not allowed in a pattern without --multiline\n"u8.ToArray());
                var runeIndex = 0;
                var offset = 0;
                while (!remaining.IsEmpty)
                {
                    if ((++runeIndex & 4095) == 0)
                        cancellationToken.ThrowIfCancellationRequested();
                    if (Rune.DecodeFromUtf8(remaining, out var rune, out var consumed) != System.Buffers.OperationStatus.Done)
                        return PatternSetBuildResult.FromError(Utf8Text.Encode(
                            $"rg: pattern {index + 1}: found invalid UTF-8 in pattern at byte offset {offset}\n"));
                    if (args.SmartCase && !hasUpperCase)
                        hasUpperCase = Rune.IsUpper(rune);
                    offset += consumed;
                    remaining = remaining[consumed..];
                }
            }
            if (args.MaxMatches == 0)
                return PatternSetBuildResult.FromPatternSet(Empty);
            var ignoreCase = args.IgnoreCase || args.SmartCase && !hasUpperCase;
            var boundary = args.WholeLine
                ? !args.Multiline ? LiteralBoundary.Record : args.Crlf ? LiteralBoundary.CrlfLine : LiteralBoundary.Line
                : args.WordMatch ? LiteralBoundary.Word : LiteralBoundary.None;
            if (args.FixedString || patterns.Count == 0)
            {
                return PatternSetBuildResult.FromPatternSet(new PatternSet(
                        patterns,
                        null,
                        ignoreCase,
                        boundary)
                    {
                        Crlf = args.Crlf,
                        Terminator = args.NullData ? (byte)0 : (byte)'\n',
                        MultilineCountsOccurrences = patterns.Any(pattern => pattern.Span.IndexOf((byte)'\n') >= 0),
                        ScanProgress = scanProgress,
                        PrintEmptyMultilineMatches = true
                    });
            }

            if (engine is null)
                return PatternSetBuildResult.FromError("rg: a regular expression engine is required\n"u8.ToArray());

            var options = new RgRegexOptions(args.UsePcre2, args.Multiline, args.Count && args.OnlyMatching,
                ignoreCase, args.WordMatch)
            {
                Crlf = args.Crlf,
                NullData = args.NullData,
                MultilineDotall = args.MultilineDotall
            };
            // Apply assertions before alternatives compete, so a shorter match cannot
            // hide a whole-line alternative. Keep the provider's original capture numbers.
            var expressions = args.WholeLine ? patterns.Select(AnchorLine).ToArray() : patterns;
            if (!engine.TryCompileRg(expressions, options, memoryBudget, cancellationToken, out var regex, out var error))
                return PatternSetBuildResult.FromError(Utf8Text.Encode($"rg: {error}\n"));

            return PatternSetBuildResult.FromPatternSet(new PatternSet(
                patterns, regex, ignoreCase, boundary)
            {
                Crlf = args.Crlf,
                Terminator = args.NullData ? (byte)0 : (byte)'\n',
                MultilineCountsOccurrences = regex.MultilineCountsOccurrences,
                PrintEmptyMultilineMatches = regex.PrintEmptyMultilineMatches
            });

            ReadOnlyMemory<byte> AnchorLine(ReadOnlyMemory<byte> pattern)
            {
                var prefix = args.Multiline ? "^(?:"u8 : "\\A(?:"u8;
                var suffix = args.Multiline ? ")$"u8 : ")\\z"u8;
                var anchored = new byte[pattern.Length + prefix.Length + suffix.Length];
                prefix.CopyTo(anchored);
                pattern.Span.CopyTo(anchored.AsSpan(prefix.Length));
                suffix.CopyTo(anchored.AsSpan(prefix.Length + pattern.Length));
                return anchored;
            }
        }

        public ReadOnlyMemory<byte> CountLiteral => _fixedString && !_ignoreCase &&
            _boundary == LiteralBoundary.None && !Crlf && Terminator == (byte)'\n' &&
            _patterns.Count == 1 && _patterns[0].Length is > 0 and <= 32 &&
            !_patterns[0].Span.Contains(Terminator) ? _patterns[0] : default;

        private IRgRegex Regex => _regex ?? throw new InvalidOperationException("Expected a compiled regex.");

        public bool IsMatch(ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
        {
            if (_patterns.Count == 0)
                return false;

            var line = TrimRecord(content);
            if (_fixedString && _boundary is LiteralBoundary.None or LiteralBoundary.Word && !NeedsUnicodeFixedMatcher(line))
                return GetFixedMatcher(cancellationToken).IsMatch(line, _boundary == LiteralBoundary.Word, cancellationToken);
            var matched = false;
            VisitMatches(line, MatchTraversal.Occurrences, cancellationToken, MatchStartLimit.Unbounded, _ =>
            {
                matched = true;
                return MatchStartLimit.Stop;
            });
            return matched;
        }

        public IEnumerable<MatchSpan> EnumerateLineMatches(
            ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
        {
            var line = TrimRecord(content);
            var spans = _fixedString
                ? EnumerateFixedMatches(line, cancellationToken, static () => MatchStartLimit.Unbounded)
                : Regex.EnumerateMatches(line, 0, MatchTraversal.Occurrences, cancellationToken, static () => MatchStartLimit.Unbounded);
            var seen = false;
            foreach (var span in spans)
            {
                // A sole match at unterminated EOF selects the line but contributes
                // no JSON submatch. The -o printer handles this special case.
                if (span.Length == 0 && span.Start == content.Length && seen)
                    continue;
                seen = true;
                yield return span;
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
