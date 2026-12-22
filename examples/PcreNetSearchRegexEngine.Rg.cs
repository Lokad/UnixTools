using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Unicode;
using System.Threading;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using PCRE;

namespace Lokad.UnixTools.Examples;

public sealed partial class PcreNetSearchRegexEngine
{
    public bool TryCompileRg(IReadOnlyList<ReadOnlyMemory<byte>> patterns, RgRegexOptions options,
        IMemoryBudget memoryBudget, CancellationToken cancellationToken,
        [NotNullWhen(true)] out IRgRegex? compiled, out string error)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            compiled = RgRegex.Build(patterns, options);
            error = compiled == null ? "a literal record terminator is not allowed in a pattern without --multiline" : string.Empty;
            return compiled != null;
        }
        catch (PcreException ex)
        {
            compiled = null;
            error = $"{(options.UsePcre2 ? "PCRE2" : "regex parse error")}: {ex.Message}";
            return false;
        }
    }

    private sealed class RgRegex(PcreRegexUtf8 expression, bool wordMatch) : IRgRegex
    {
        private bool PcreWordMode { get; init; }
        private bool HasRepeatedCallouts { get; init; }
        // JIT keeps PCRE's default 32KiB stack; MatchLimit applies to both engines.
        private static readonly PcreMatchSettings Utf8MatchSettings = new()
        {
            MatchLimit = 100_000,
            DepthLimit = 256,
            HeapLimit = 256
        };

        private const long MaximumUtf8ValidationBytes = 512L * 1024 * 1024;
        // One handle serves all of the invocation's sequential searches.
        private long _utf8ValidationBytes;
        // Borrowed only during traversal: nested occurrence extraction can reuse validation.
        private ReadOnlyMemory<byte> _validatedUtf8Input;

        public bool MultilineCountsOccurrences { get; private init; }
        public bool PrintEmptyMultilineMatches { get; private init; }
        private PcreRegexUtf8? ByteOffsetRegex { get; init; }

        // Match buffers are local to each enumeration.
        public void Dispose() { }

        public static RgRegex? Build(IReadOnlyList<ReadOnlyMemory<byte>> patterns, RgRegexOptions args)
        {
            // Byte offsets preserve input slices, including NUL and malformed UTF-8.
            var options = PcreOptions.Ucp | PcreOptions.AutoCallout;
            if (!args.UsePcre2 || args.Multiline || args.CountOnlyMatching)
                options |= PcreOptions.NeverBackslashC;
            if (args.Multiline)
                options |= PcreOptions.MultiLine;
            if (args.Multiline && args.MultilineDotall)
                options |= PcreOptions.Singleline;
            if (args.IgnoreCase)
                options |= PcreOptions.IgnoreCase;
            var pattern = BuildAlternation(patterns, args.WordMatch, args.UsePcre2);
            var settings = new PcreRegexSettings
            {
                Options = options,
                NewLine = args.Crlf ? PcreNewLine.AnyCrLf : PcreNewLine.Lf,
                ExtraCompileOptions = args.UsePcre2 ? PcreExtraCompileOptions.None : PcreExtraCompileOptions.AsciiPosix
            };
            var regex = new PcreRegexUtf8(pattern, settings);
            var items = GetPatternItems(regex, out var repeatedCallouts);
            // Generated word assertions must not change line selection or counting.
            var analysis = args.Multiline ? AnalyzeMultilinePattern(items, pattern, settings) : default;
            if (!args.UsePcre2)
            {
                var normalized = NormalizeDefaultWords(pattern, items, args);
                if (normalized == null)
                    return null;
                if (normalized != pattern)
                {
                    pattern = normalized;
                    regex = new PcreRegexUtf8(pattern, settings);
                    items = GetPatternItems(regex, out repeatedCallouts);
                }
            }
            // The interpreter validates every remaining suffix with MatchInvalidUtf.
            // JIT checks malformed bytes as it matches, avoiding quadratic counts.
            // It also handles empty matches at byte offsets with the original assertions.
            settings.Options |= PcreOptions.MatchInvalidUtf | PcreOptions.Compiled;
            var byteOffsetRegex = new PcreRegexUtf8(pattern, settings);
            var multilineCountsOccurrences = args.UsePcre2 || analysis.ConsumesLineFeed || analysis.ContainsLineAnchor;
            return new RgRegex(regex, args.WordMatch)
            {
                MultilineCountsOccurrences = multilineCountsOccurrences,
                PrintEmptyMultilineMatches = !args.UsePcre2
                    && !analysis.ConsumesLineFeed && !analysis.ContainsLineAnchor,
                ByteOffsetRegex = byteOffsetRegex,
                PcreWordMode = args.UsePcre2,
                HasRepeatedCallouts = repeatedCallouts
            };

            static PcreCalloutInfo[] GetPatternItems(PcreRegexUtf8 regex, out bool repeatedCallouts)
            {
                var callouts = regex.PatternInfo.Callouts;
                var items = callouts.DistinctBy(item => item.PatternPosition)
                    .OrderBy(item => item.PatternPosition).ToArray();
                repeatedCallouts = items.Length != callouts.Count;
                return items;
            }

            // Inspect only parsed items. The same bytes can occur in ignored
            // comments, literal backslashes and classes with other choices.
            static bool IsTerminator(ReadOnlySpan<char> item, RgRegexOptions args)
            {
                if (item.IsEmpty)
                    return false;
                var singleton = item[0] == '[';
                if (singleton)
                    item = item[1..];
                if (item.IsEmpty)
                    return false;
                var value = (int)item[0];
                var length = 1;
                if (item[0] == '\\' && item.Length >= 2)
                {
                    length = 2;
                    if (item[1] == 'n') value = '\n';
                    else if (item[1] == 'r') value = '\r';
                    else if (item[1] == 'x' && item.Length >= 4)
                    {
                        var braces = item[2] == '{';
                        var end = braces ? item.IndexOf('}') : 4;
                        if (end < 3 || !int.TryParse(item[(braces ? 3 : 2)..end], System.Globalization.NumberStyles.HexNumber,
                            System.Globalization.CultureInfo.InvariantCulture, out value))
                            return false;
                        length = end + (braces ? 1 : 0);
                    }
                    else return false;
                }
                return (!singleton || item.Length > length && item[length] == ']') &&
                    (value == (args.NullData ? 0 : '\n') || args.Crlf && value == '\r');
            }

            static string? NormalizeDefaultWords(string pattern, IReadOnlyList<PcreCalloutInfo> items, RgRegexOptions args)
            {
                // Match UnicodeFixedMatcher's word scalars, not PCRE's broader numbers
                // and narrower marks. PCRE identifies items; class rewriting also
                // preserves ignored text that PCRE includes after an item.
                const string wordCharacters = @"\p{L}\p{Nl}\p{M}\p{Nd}\p{Pc}\x{200C}\x{200D}";
                const string word = $"[{wordCharacters}]";
                const string nonWord = $"[^{wordCharacters}]";
                var bytes = Encoding.UTF8.GetBytes(pattern);
                StringBuilder? output = null;
                var copied = 0;
                foreach (var item in items)
                {
                    if (item.NextPatternItemLength == 0 || item.PatternPosition < copied)
                        continue;
                    var text = Encoding.UTF8.GetString(bytes.AsSpan(item.PatternPosition, item.NextPatternItemLength));
                    if (!args.Multiline && IsTerminator(text, args))
                        return null;
                    var replacement = text.StartsWith('[') ? NormalizeClass(text) : text;
                    if (text.StartsWith(@"\w", StringComparison.Ordinal))
                        replacement = word + text[2..];
                    else if (text.StartsWith(@"\W", StringComparison.Ordinal))
                        replacement = nonWord + text[2..];
                    else if (text.StartsWith(@"\b", StringComparison.Ordinal))
                        replacement = $@"(?:(?<!{word})(?={word})|(?<={word})(?!{word}))" + text[2..];
                    else if (text.StartsWith(@"\B", StringComparison.Ordinal))
                        // An empty assertion must not succeed inside a UTF-8 scalar.
                        replacement = $@"(?=\p{{Any}}|\z)(?:(?<={word})(?={word})|(?<!{word})(?!{word}))" + text[2..];
                    if (replacement == text)
                        continue;
                    output ??= new StringBuilder(pattern.Length);
                    output.Append(Encoding.UTF8.GetString(bytes.AsSpan(copied, item.PatternPosition - copied)));
                    output.Append(replacement);
                    copied = item.PatternPosition + item.NextPatternItemLength;
                }
                return output == null ? pattern : output.Append(Encoding.UTF8.GetString(bytes.AsSpan(copied))).ToString();

                string NormalizeClass(string text)
                {
                    // A quoted literal '[' is also exposed as a callout item.
                    if (text.Length < 2)
                        return text;
                    var inverted = text[1] == '^';
                    var start = inverted ? 2 : 1;
                    var end = FindClassEnd(text, 0);
                    StringBuilder? alternatives = null;
                    for (var index = start; index < end; index++)
                    {
                        if (text[index] != '\\')
                            continue;
                        if (index + 1 >= end || text[index + 1] is not ('w' or 'W'))
                        {
                            index = EscapeEnd(text, index) - 1;
                            continue;
                        }
                        alternatives ??= new StringBuilder();
                        AppendLiteralPart(start, index);
                        if (alternatives.Length > 0)
                            alternatives.Append('|');
                        alternatives.Append(text[++index] == 'w' ? word : nonWord);
                        start = index + 1;
                    }
                    if (alternatives == null || end == text.Length)
                        return text;
                    AppendLiteralPart(start, end);
                    // Alternation preserves ordinary class syntax and inline options;
                    // negation excludes that union before consuming one Unicode scalar.
                    return (inverted ? $@"(?:(?!(?:{alternatives}))\p{{Any}})" : $"(?:{alternatives})") + text[(end + 1)..];

                    void AppendLiteralPart(int first, int last)
                    {
                        if (first == last || alternatives == null)
                            return;
                        if (alternatives.Length > 0)
                            alternatives.Append('|');
                        alternatives.Append('[');
                        if (text[first] == '^')
                            alternatives.Append('\\');
                        alternatives.Append(text.AsSpan(first, last - first)).Append(']');
                    }
                }
            }

            // PCRE owns tokenization, including classes, escapes, quantifiers and comments.
            // Inspect line-consuming items without rewriting the expression used for matching.
            static MultilinePatternAnalysis AnalyzeMultilinePattern(
                IReadOnlyList<PcreCalloutInfo> items, string pattern, PcreRegexSettings settings)
            {
                var bytes = Encoding.UTF8.GetBytes(pattern);
                var options = settings.Options & ~PcreOptions.AutoCallout;
                var scopes = new Stack<RegexAnalysisScope>();
                var consumesLineFeed = false;
                var containsLineAnchor = false;
                foreach (var callout in items)
                {
                    if (callout.NextPatternItemLength == 0)
                        continue;
                    var item = Encoding.UTF8.GetString(bytes.AsSpan(callout.PatternPosition, callout.NextPatternItemLength));
                    if (item[0] == '(')
                    {
                        var previous = options;
                        var cursor = item.StartsWith("(?", StringComparison.Ordinal) ? 2 : 1;
                        if (cursor == 2)
                            options = ReadInlineOptions(item, ref cursor, options);
                        if (cursor > 2 && cursor < item.Length && item[cursor] == ')')
                            continue;
                        scopes.Push(new RegexAnalysisScope(previous, consumesLineFeed, containsLineAnchor));
                        consumesLineFeed = false;
                        containsLineAnchor = false;
                        continue;
                    }
                    if (item[0] == ')' && scopes.TryPop(out var scope))
                    {
                        // Ask PCRE whether this group's quantifier can consume anything,
                        // covering equivalent spellings such as {0}, {00} and {0,0}.
                        var repeat = CompileItem("(?:\\n)" + item[1..]).Match("\n"u8, PcreMatchOptions.PartialSoft);
                        var canRepeat = repeat.IsPartialMatch || repeat.Success && repeat.Length > 0;
                        consumesLineFeed = scope.ConsumesLineFeed || canRepeat && consumesLineFeed;
                        containsLineAnchor = scope.ContainsLineAnchor || canRepeat && containsLineAnchor;
                        options = scope.Options;
                        continue;
                    }
                    if (item[0] == '|')
                        continue;
                    if (item[0] is '^' or '$' || item.StartsWith("\\A", StringComparison.Ordinal)
                        || item.StartsWith("\\z", StringComparison.Ordinal) || item.StartsWith("\\Z", StringComparison.Ordinal))
                    {
                        containsLineAnchor = true;
                        continue;
                    }
                    if (item.StartsWith("\\b", StringComparison.Ordinal) || item.StartsWith("\\B", StringComparison.Ordinal))
                        continue;
                    if (item.Length == 1 && item[0] is not ('.' or '\n'))
                        continue;
                    try
                    {
                        var atom = CompileItem(item);
                        var match = atom.Match("\n"u8, PcreMatchOptions.PartialSoft);
                        consumesLineFeed |= match.IsPartialMatch || match.Success && match.Length > 0;
                    }
                    catch (PcrePatternException)
                    {
                        // Backreferences cannot be compiled outside their enclosing pattern.
                        consumesLineFeed = true;
                    }
                }
                return new MultilinePatternAnalysis(consumesLineFeed, containsLineAnchor);

                PcreRegexUtf8 CompileItem(string item) => new(item, new PcreRegexSettings
                {
                    Options = options,
                    NewLine = settings.NewLine,
                    ExtraCompileOptions = settings.ExtraCompileOptions
                });
            }
        }

        // PCRE escapes can contain regex punctuation, notably \Q...\E and \c].
        private static int EscapeEnd(string pattern, int start)
        {
            if (start + 1 == pattern.Length)
                return pattern.Length;
            var escaped = pattern[start + 1];
            if (escaped == 'Q')
            {
                var end = pattern.IndexOf(@"\E", start + 2, StringComparison.Ordinal);
                return end < 0 ? pattern.Length : end + 2;
            }
            if (escaped == 'c')
                return Math.Min(pattern.Length, start + 3);
            if (escaped is 'p' or 'P' or 'x' or 'o' or 'N' or 'u'
                && start + 2 < pattern.Length && pattern[start + 2] == '{')
            {
                var end = pattern.IndexOf('}', start + 3);
                return end < 0 ? pattern.Length : end + 1;
            }
            return start + 2;
        }

        // Unlike POSIX bracket scanning, PCRE permits escaped delimiters and quoted text.
        private static int FindClassEnd(string pattern, int start)
        {
            var first = start + 1;
            if (first < pattern.Length && pattern[first] == '^')
                first++;
            for (var index = first; index < pattern.Length; index++)
            {
                if (pattern[index] == ']' && index != first)
                    return index;
                if (pattern[index] == '\\')
                    index = EscapeEnd(pattern, index) - 1;
                else if (pattern[index] == '[' && index + 1 < pattern.Length && pattern[index + 1] == ':')
                {
                    var end = pattern.IndexOf(":]", index + 2, StringComparison.Ordinal);
                    if (end >= 0)
                        index = end + 1;
                }
            }
            return pattern.Length;
        }

        private static PcreOptions ReadInlineOptions(string pattern, ref int cursor, PcreOptions options)
        {
            var enabled = true;
            while (cursor < pattern.Length && "imsxUnrJ-".Contains(pattern[cursor]))
            {
                var flag = pattern[cursor++] switch
                {
                    's' => PcreOptions.Singleline,
                    'x' => PcreOptions.Extended,
                    _ => PcreOptions.None
                };
                if (pattern[cursor - 1] == '-') enabled = false;
                options = enabled ? options | flag : options & ~flag;
            }
            return options;
        }

        private static string BuildAlternation(
            IReadOnlyList<ReadOnlyMemory<byte>> patterns,
            bool wordMatch,
            bool usePcre2)
        {
            if (patterns.Count == 1)
            {
                var singlePattern = GetPatternText(patterns[0]);
                return wordMatch ? WrapWordMatch(singlePattern) : singlePattern;
            }

            var builder = new StringBuilder();

            for (var index = 0; index < patterns.Count; index++)
            {
                if (index > 0)
                    builder.Append('|');

                builder.Append("(?:");
                builder.Append(GetPatternText(patterns[index]));
                builder.Append(')');
            }

            return wordMatch ? WrapWordMatch(builder.ToString()) : builder.ToString();

            static string WrapWordMatch(string pattern) => $"(?<!\\w)(?:{pattern})(?!\\w)";

            string GetPatternText(ReadOnlyMemory<byte> pattern)
            {
                var patternText = Encoding.UTF8.GetString(pattern.Span);
                return usePcre2 ? patternText : NormalizeDefaultEscapes(patternText);
            }

            // Adapt default syntax before PCRE compilation. Group assertions so they
            // can be quantified; preserve literal/comment contexts and capture numbering.
            static string NormalizeDefaultEscapes(string pattern)
            {
                var builder = new StringBuilder(pattern.Length);
                var scopes = new Stack<PcreOptions>();
                var options = PcreOptions.None;
                var classEnd = -1;
                for (var index = 0; index < pattern.Length;)
                {
                    if (index > classEnd)
                    {
                        if (pattern[index] == '#' && (options & PcreOptions.Extended) != 0)
                        {
                            var end = pattern.IndexOf('\n', index);
                            if (end < 0) end = pattern.Length;
                            builder.Append(pattern.AsSpan(index, end - index));
                            index = end;
                            continue;
                        }
                        if (pattern.AsSpan(index).StartsWith("(?#", StringComparison.Ordinal))
                        {
                            var end = pattern.IndexOf(')', index + 3);
                            end = end < 0 ? pattern.Length : end + 1;
                            builder.Append(pattern.AsSpan(index, end - index));
                            index = end;
                            continue;
                        }
                        if (pattern[index] == '[')
                            classEnd = FindClassEnd(pattern, index);
                        else if (pattern[index] == '(')
                        {
                            var previous = options;
                            var cursor = index + 1;
                            if (cursor < pattern.Length && pattern[cursor] == '?')
                            {
                                cursor++;
                                options = ReadInlineOptions(pattern, ref cursor, options);
                            }
                            if (cursor > index + 2 && cursor < pattern.Length && pattern[cursor] == ')')
                            {
                                builder.Append(pattern.AsSpan(index, cursor + 1 - index));
                                index = cursor + 1;
                                continue;
                            }
                            scopes.Push(previous);
                        }
                        else if (pattern[index] == ')' && scopes.TryPop(out var previous))
                            options = previous;
                        else if (pattern[index] is '^' or '$')
                        {
                            builder.Append("(?:").Append(pattern[index++]).Append(')');
                            continue;
                        }
                    }
                    if (pattern[index] != '\\')
                    {
                        builder.Append(pattern[index]);
                        index++;
                        continue;
                    }

                    var escapeEnd = EscapeEnd(pattern, index);
                    var escaped = index + 1 < pattern.Length ? pattern[index + 1] : '\0';
                    if (index > classEnd && escaped is 'b' or 'B' or 'A' or 'Z' or 'z' or 'G')
                        builder.Append("(?:").Append(pattern.AsSpan(index, escapeEnd - index)).Append(')');
                    else if (escaped is 'v' or 's' or 'S')
                    {
                        builder.Append(escaped switch
                        {
                            'v' => @"\x0B",
                            's' => @"\p{White_Space}",
                            _ => @"\P{White_Space}"
                        });
                    }
                    else if (escaped == 'u')
                    {
                        if (HasFourHexDigits(pattern.AsSpan(index + 2)))
                        {
                            builder.Append(@"\x{").Append(pattern.AsSpan(index + 2, 4)).Append('}');
                            index += 6;
                            continue;
                        }
                        else if (index + 2 < pattern.Length && pattern[index + 2] == '{')
                            builder.Append(@"\x").Append(pattern.AsSpan(index + 2, escapeEnd - index - 2));
                        else
                            builder.Append(@"\\u");
                    }
                    else
                        builder.Append(pattern.AsSpan(index, escapeEnd - index));
                    index = escapeEnd;
                }

                return builder.ToString();

                static bool HasFourHexDigits(ReadOnlySpan<char> value)
                {
                    if (value.Length < 4)
                        return false;

                    for (var index = 0; index < 4; index++)
                    {
                        if (!IsHexDigit(value[index]))
                            return false;
                    }

                    return true;
                }

                static bool IsHexDigit(char value) =>
                    value is >= '0' and <= '9' or >= 'A' and <= 'F' or >= 'a' and <= 'f';
            }
        }

        public IEnumerable<MatchSpan> EnumerateMatches(
            ReadOnlyMemory<byte> content,
            int searchStart,
            MatchTraversal traversal,
            CancellationToken cancellationToken,
            Func<MatchStartLimit> getLimit)
        {
            var lastStart = Math.Min(content.Length, getLimit().InclusiveOffset);
            if (lastStart < 0)
                yield break;
            var regex = expression;
            cancellationToken.ThrowIfCancellationRequested();
            var matchOptions = PcreMatchOptions.None;
            var validatesEachMatch = false;
            var hasByteEscape = regex.PatternInfo.HasBackslashC;
            if (ByteOffsetRegex is { PatternInfo.IsCompiled: true } compiledRegex)
                regex = compiledRegex;
            else if (hasByteEscape && ByteOffsetRegex is { } byteRegex)
            {
                // \C disables UTF-8 JIT and can end inside a scalar. The validated
                // interpreter skips continuation bytes safely on the next search.
                regex = byteRegex;
                validatesEachMatch = true;
            }
            else if (content.Equals(_validatedUtf8Input) || Utf8.IsValid(content.Span))
                // As in grep and jq, validate once. The offset check below prevents
                // unchecked interpreter calls inside UTF-8 scalars.
                matchOptions = PcreMatchOptions.NoUtfCheck;
            else if (ByteOffsetRegex is { } malformedRegex)
            {
                regex = malformedRegex;
                validatesEachMatch = true;
            }
            const int nativeStepsPerByte = 8;
            // Generated Unicode word assertions use more callouts than native steps.
            const int calloutsPerByte = 16;
            var matchLimit = (long)nativeStepsPerByte * content.Length;
            var trackScanProgress = matchLimit > Utf8MatchSettings.MatchLimit;
            var subjectStart = 0;
            var furthestOffset = 0;
            var matchCallouts = 0L;
            PcreRefCalloutFunc8Bit checkSearch = callout =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Limit new attempts, not their current position: accepted starts
                // may still need lookahead or a match spanning subsequent lines.
                if (subjectStart + callout.StartOffset > lastStart)
                    return PcreCalloutResult.Abort;
                if (trackScanProgress)
                {
                    // Only visited bytes fund extra work. An unvisited multiline
                    // suffix must not increase an early attempt's backtracking budget.
                    furthestOffset = Math.Max(furthestOffset, subjectStart + callout.CurrentOffset);
                    if (++matchCallouts > Utf8MatchSettings.MatchLimit + (long)calloutsPerByte * (furthestOffset - searchStart))
                        return (PcreCalloutResult)PcreErrorCode.MatchLimit;
                }
                return PcreCalloutResult.Pass;
            };
            // Native PCRE steps also keep an overall size-proportional ceiling.
            // Short subjects reuse the original settings and work limit.
            var matchSettings = Utf8MatchSettings;
            if (trackScanProgress)
                matchSettings = new PcreMatchSettings
                {
                    MatchLimit = (uint)Math.Min(uint.MaxValue, matchLimit),
                    DepthLimit = Utf8MatchSettings.DepthLimit,
                    HeapLimit = Utf8MatchSettings.HeapLimit
                };
            // PCRE.NET 1.4.0's reusable buffer rejects duplicate callout positions from
            // counted groups. Span matching avoids that map and keeps the same limits
            // and cancellation callback; ordinary patterns retain buffer reuse.
            using var matchBuffer = HasRepeatedCallouts ? null : regex.CreateMatchBuffer(matchSettings);
            var previousEnd = -1;
            var previousValidatedInput = _validatedUtf8Input;
            try
            {
                if (matchOptions == PcreMatchOptions.NoUtfCheck)
                    _validatedUtf8Input = content;
                while (searchStart <= lastStart
                    && (traversal != MatchTraversal.MultilineSelection || searchStart < content.Length))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (validatesEachMatch)
                    {
                        // Unsupported JIT patterns fall back to the interpreter. Bound its
                        // validation work, which PCRE's match limit does not include. Charge
                        // the whole subject to allow for validation before lookbehind matches.
                        _utf8ValidationBytes += content.Length;
                        if (_utf8ValidationBytes > MaximumUtf8ValidationBytes)
                            throw new UnixSearchRegexException("regex UTF-8 validation exceeds 512MiB; narrow the search");
                    }
                    // Unchecked matching is safe only at scalar boundaries. PCRE's JIT
                    // accepts continuation offsets with MatchInvalidUtf; the interpreter
                    // cannot preserve those empty-match positions. With \C, use
                    // its validated byte-offset handling instead of unchecked calls.
                    if (traversal != MatchTraversal.InvertedLineSelection
                        && (validatesEachMatch || matchOptions == PcreMatchOptions.NoUtfCheck)
                        && !hasByteEscape
                        && searchStart > 0 && searchStart < content.Length
                        && (content.Span[searchStart] & 0xc0) == 0x80)
                        throw new UnixSearchRegexException("empty matches within UTF-8 characters require JIT compilation");
                    // Selection sees the remaining suffix. Occurrence extraction keeps
                    // the full subject for assertions, including lookbehind before its range.
                    subjectStart = traversal == MatchTraversal.Occurrences ? 0 : searchStart;
                    if (!TryMatch(out var found))
                        break;
                    var matchStart = found.Start;
                    var matchEnd = matchStart + found.Length;
                    searchStart = matchEnd;
                    if (traversal == MatchTraversal.InvertedLineSelection)
                    {
                        if (searchStart == content.Length)
                            searchStart++;
                        else if (found.Length == 0 || content.Span[searchStart - 1] != (byte)'\n')
                        {
                            var newline = content.Span[searchStart..].IndexOf((byte)'\n');
                            searchStart = newline < 0 ? content.Length + 1 : searchStart + newline + 1;
                        }
                    }
                    else if (found.Length == 0)
                        searchStart++;
                    if (traversal == MatchTraversal.Occurrences && found.Length == 0 && matchStart == previousEnd)
                        continue;
                    previousEnd = found.Length > 0 ? matchEnd : -1;
                    if (wordMatch && !PcreWordMode && found.Length == 0 && matchStart < content.Length
                        && (content.Span[matchStart] & 0xc0) == 0x80)
                        continue;
                    if (matchStart > lastStart)
                        break;
                    yield return new MatchSpan(matchStart, found.Length);
                    lastStart = Math.Min(content.Length, getLimit().InclusiveOffset);
                }
            }
            finally
            {
                _validatedUtf8Input = previousValidatedInput;
            }
            cancellationToken.ThrowIfCancellationRequested();

            bool TryMatch(out MatchSpan span)
            {
                matchCallouts = 0;
                furthestOffset = searchStart;
                try
                {
                    var match = matchBuffer is { } buffer
                        ? buffer.Match(content.Span[subjectStart..], searchStart - subjectStart, matchOptions, checkSearch)
                        : regex.Match(content.Span[subjectStart..], searchStart - subjectStart,
                            matchOptions, checkSearch, matchSettings);
                    span = new MatchSpan(subjectStart + match.Index, match.Length);
                    return match.Success;
                }
                catch (PcreCalloutException ex) when (ex.InnerException is OperationCanceledException canceled)
                {
                    ExceptionDispatchInfo.Capture(canceled).Throw();
                    throw;
                }
                catch (PcreException ex)
                {
                    throw new UnixSearchRegexException($"regex matching failed: {ex.Message}", ex);
                }
            }
        }

        private readonly record struct MultilinePatternAnalysis(
            bool ConsumesLineFeed, bool ContainsLineAnchor);

        private readonly record struct RegexAnalysisScope(
            PcreOptions Options, bool ConsumesLineFeed, bool ContainsLineAnchor);
    }
}
