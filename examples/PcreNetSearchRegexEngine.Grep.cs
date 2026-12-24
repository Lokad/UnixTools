using System;
using System.Buffers;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Unicode;
using System.Threading;
using Lokad.UnixTools.Hosting.Memory;
using PCRE;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Examples;

/// <summary>PCRE.NET provider for grep and rg, including GNU BRE and ERE translation.</summary>
public sealed partial class PcreNetSearchRegexEngine : IUnixSearchRegexEngine
{
    public static PcreNetSearchRegexEngine Instance { get; } = new();

    public bool TryCompileGrep(IReadOnlyList<ReadOnlyMemory<byte>> patterns, GrepRegexOptions options,
        IMemoryBudget memoryBudget, CancellationToken cancellationToken,
        [NotNullWhen(true)] out IGrepRegex? compiled, out string error)
    {
        try
        {
            compiled = PatternSet.Build(patterns, options, memoryBudget, cancellationToken);
            error = string.Empty;
            return true;
        }
        catch (PcrePatternException ex)
        {
            compiled = null;
            error = options.Syntax == GrepRegexSyntax.Perl
                ? $"invalid Perl regular expression: {ex.Message}"
                : $"invalid regular expression: {ex.Message}";
            return false;
        }
    }

    private sealed class PatternSet : IGrepRegex, IGrepRecordCounter
    {
        // PCRE2 defaults to ten million backtracking steps, which is excessive for one grep match.
        private const uint PosixMatchLimit = 100_000;
        private static readonly PcreMatchSettings PosixMatchSettings = new()
        {
            MatchLimit = PosixMatchLimit,
            HeapLimit = PcreNetUnixRegexEngine.HeapLimitKiB
        };
        private static readonly PcreMatchSettings PerlMatchSettings = new()
        {
            HeapLimit = PcreNetUnixRegexEngine.HeapLimitKiB
        };

        private readonly IReadOnlyList<PosixRegexMatcher> _compiledRegexes;
        private readonly IReadOnlyList<PcreRegexMatcher> _compiledPcreRegexes;
        private OnlyMatchCursor? _cursor;
        private byte[][]? _literalAlternatives;
        private readonly MemoryCapacity _decodedMemory;
        private readonly ByteMemoryBuilder _normalizedOutput;
        private bool _disposed;

        private PatternSet(IReadOnlyList<PosixRegexMatcher> posix, IReadOnlyList<PcreRegexMatcher> perl,
            IMemoryBudget memoryBudget)
        {
            _compiledRegexes = posix;
            _compiledPcreRegexes = perl;
            _decodedMemory = new MemoryCapacity(memoryBudget, 0);
            _normalizedOutput = new ByteMemoryBuilder(0, memoryBudget);
        }

        public static PatternSet Build(IReadOnlyList<ReadOnlyMemory<byte>> patterns, GrepRegexOptions args,
            IMemoryBudget memoryBudget, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var needsOnlyMatchExtraction = args.ExtractMatches;

            static string WrapWordPattern(string pattern) =>
                $"(?<![0-9A-Za-z_])(?:{pattern})(?![0-9A-Za-z_])";

            List<TMatcher> CompileMatchers<TMatcher>(
                IReadOnlyList<string> patternTexts,
                Func<int, bool> canAggregate,
                Func<string, TMatcher> compile)
                where TMatcher : class, IDisposable
            {
                var matchers = new List<TMatcher>(patternTexts.Count);
                try
                {
                    var start = 0;
                    while (start < patternTexts.Count)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!canAggregate(start))
                        {
                            matchers.Add(compile(patternTexts[start]));
                            start++;
                            continue;
                        }

                        var end = start + 1;
                        while (end < patternTexts.Count && canAggregate(end))
                        {
                            end++;
                        }

                        AddRange(start, end - start);
                        start = end;
                    }

                    return matchers;
                }
                catch
                {
                    foreach (var matcher in matchers)
                    {
                        matcher.Dispose();
                    }

                    throw;
                }

                void AddRange(int start, int count)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (count == 1)
                    {
                        matchers.Add(compile(patternTexts[start]));
                        return;
                    }

                    try
                    {
                        matchers.Add(compile(BuildAlternation(start, count)));
                    }
                    catch (PcrePatternException)
                    {
                        // Splitting both isolates an invalid original expression for its normal
                        // diagnostic and retains aggregation around otherwise incompatible peers.
                        var firstCount = count / 2;
                        AddRange(start, firstCount);
                        AddRange(start + firstCount, count - firstCount);
                    }
                }

                string BuildAlternation(int start, int count)
                {
                    if (count == 1)
                    {
                        return patternTexts[start];
                    }

                    var builder = new StringBuilder();
                    // Branch reset keeps numeric capture and backreference indices local to each
                    // original pattern, as they were when the patterns were validated separately.
                    builder.Append("(?|");
                    for (var offset = 0; offset < count; offset++)
                    {
                        if (offset > 0)
                        {
                            builder.Append('|');
                        }

                        builder.Append("(?:");
                        builder.Append(patternTexts[start + offset]);
                        builder.Append(')');
                    }

                    builder.Append(')');
                    return builder.ToString();
                }
            }

            static bool CanAggregatePcrePattern(string pattern)
            {
                var inCharacterClass = false;
                for (var index = 0; index < pattern.Length; index++)
                {
                    var value = pattern[index];
                    if (value == '\\' && index + 1 < pattern.Length)
                    {
                        var escaped = pattern[index + 1];
                        if (!inCharacterClass
                            && escaped == 'g'
                            && index + 2 < pattern.Length
                            && pattern[index + 2] is '<' or '\'')
                        {
                            return false;
                        }

                        index++;
                        continue;
                    }

                    if (value == '[' && !inCharacterClass)
                    {
                        inCharacterClass = true;
                        continue;
                    }

                    if (value == ']' && inCharacterClass)
                    {
                        inCharacterClass = false;
                        continue;
                    }

                    if (inCharacterClass
                        || value != '('
                        || index + 1 >= pattern.Length)
                    {
                        continue;
                    }

                    var marker = pattern[index + 1];
                    if (marker == '*')
                    {
                        // Backtracking control verbs can suppress sibling alternatives.
                        return false;
                    }

                    if (marker != '?' || index + 2 >= pattern.Length)
                    {
                        continue;
                    }

                    marker = pattern[index + 2];
                    if (marker is 'R' or '&' or '+' or '-' or >= '0' and <= '9'
                        || marker == 'P'
                        && index + 3 < pattern.Length
                        && pattern[index + 3] == '>')
                    {
                        // Whole-pattern and numbered subroutines would target the aggregate.
                        return false;
                    }
                }

                return true;
            }

            if (args.Syntax == GrepRegexSyntax.Perl)
            {
                var settings = new PcreRegexSettings
                {
                    NewLine = PcreNewLine.Lf,
                    Options = PcreOptions.DollarEndOnly | (args.IgnoreCase ? PcreOptions.IgnoreCase : PcreOptions.None)
                };
                var patternTexts = new List<string>(patterns.Count);
                var pcreAggregateEligibility = new List<bool>(patterns.Count);
                foreach (var pattern in patterns)
                {
                    var patternText = Utf8Text.Decode(pattern);
                    pcreAggregateEligibility.Add(CanAggregatePcrePattern(patternText));
                    if (args.WordMatch && !args.WholeLine)
                    {
                        patternText = WrapWordPattern(patternText);
                    }

                    if (args.WholeLine)
                    {
                        patternText = $"^(?:{patternText})$";
                    }

                    patternTexts.Add(patternText);
                }

                var pcreRegexes = CompileMatchers(
                    patternTexts,
                    index => !needsOnlyMatchExtraction && pcreAggregateEligibility[index],
                    pattern => new PcreRegexMatcher(pattern, settings, memoryBudget));
                return new PatternSet([], pcreRegexes, memoryBudget);
            }

            string TranslateRegexPattern(ReadOnlyMemory<byte> pattern)
            {
                var patternStr = Utf8Text.Decode(pattern);
                var netPattern = args.Syntax == GrepRegexSyntax.Extended
                    ? PosixRegexDialect.TranslateEreToNet(patternStr, gnuEscapes: true)
                    : PosixRegexDialect.TranslateBreToNet(patternStr, gnuEscapes: true);
                if (args.WordMatch && !args.WholeLine)
                {
                    netPattern = WrapWordPattern(netPattern);
                }

                if (args.WholeLine)
                {
                    netPattern = "^(?:" + netPattern + ")$";
                }

                return netPattern;
            }

            var translatedPatterns = new List<string>(patterns.Count);
            var posixAggregateEligibility = new List<bool>(patterns.Count);
            foreach (var pattern in patterns)
            {
                var translatedPattern = TranslateRegexPattern(pattern);
                translatedPatterns.Add(translatedPattern);
                posixAggregateEligibility.Add(CanAggregatePcrePattern(translatedPattern));
            }

            var pcreOptions = args.IgnoreCase
                ? PcreOptions.IgnoreCase
                : PcreOptions.None;
            var regexes = CompileMatchers(
                translatedPatterns,
                index => !needsOnlyMatchExtraction && posixAggregateEligibility[index],
                pattern => new PosixRegexMatcher(
                    pattern,
                    pcreOptions,
                    needsOnlyMatchExtraction,
                    memoryBudget));
            var result = new PatternSet(regexes, [], memoryBudget);
            // After normal validation, short ASCII literal alternatives need no native call
            // for a boolean match. Keep the compiled matcher for captures and long subjects.
            if (args.Syntax == GrepRegexSyntax.Extended && !args.IgnoreCase && !args.WordMatch &&
                !args.WholeLine && !args.ExtractMatches && patterns.Count == 1 && patterns[0].Length <= 64)
            {
                var pattern = patterns[0].Span;
                if (pattern.Count((byte)'|') < 4 &&
                    pattern.IndexOfAnyExcept("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_| "u8) < 0)
                {
                    var words = Encoding.ASCII.GetString(pattern).Split('|');
                    result._literalAlternatives = Array.ConvertAll(words, Encoding.ASCII.GetBytes);
                }
            }
            return result;
        }

        public bool TryCountMatchingRecords(ReadOnlySpan<byte> window, byte terminator,
            CancellationToken cancellationToken, out int matches)
        {
            matches = 0;
            if (_literalAlternatives is not { } words || window.Length > 65536 ||
                !window.IsEmpty && window[^1] != terminator)
                return false;

            // Remember the next occurrence of each alternative. A frequent word must
            // not cause repeated scans of the whole remaining window for a rare one.
            Span<int> next = stackalloc int[words.Length];
            next.Fill(-1);
            foreach (var word in words)
                if (word.Length == 0 || word.AsSpan().Contains(terminator))
                    return false;

            var start = 0;
            while (start < window.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var hit = window.Length;
                for (var i = 0; i < words.Length; i++)
                {
                    if (next[i] < start)
                    {
                        var offset = window[start..].IndexOf(words[i]);
                        next[i] = offset < 0 ? window.Length : start + offset;
                    }
                    hit = Math.Min(hit, next[i]);
                }
                if (hit == window.Length)
                    break;
                matches++;
                start = hit + window[hit..].IndexOf(terminator) + 1;
            }
            return true;
        }

        public bool IsMatch(ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
        {
            try
            {
                return Matches(content, cancellationToken);
            }
            catch (PcreMatchException ex)
            {
                throw new UnixSearchRegexException(ex.Message, ex);
            }
        }

        public IGrepMatches FindMatches(ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
        {
            try
            {
                // grep consumes one record at a time. Reuse the cursor across records.
                _cursor ??= new OnlyMatchCursor(this);
                _cursor.Start(content, cancellationToken);
                return _cursor;
            }
            catch (PcreMatchException ex)
            {
                throw new UnixSearchRegexException(ex.Message, ex);
            }
        }

        private bool Matches(ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
        {
            var line = content.Span;
            if (_literalAlternatives != null && line.Length <= 65536)
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var literal in _literalAlternatives)
                    if (line.IndexOf(literal) >= 0)
                        return true;
                return false;
            }
            if (_compiledPcreRegexes.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var validUtf8 = Utf8.IsValid(line);
                var firstFragment = validUtf8 ? new Utf8Fragment(0, line.Length)
                    : ReadUtf8Fragment(line, 0, cancellationToken);
                foreach (var regex in _compiledPcreRegexes)
                {
                    var fragment = firstFragment;
                    var matched = FindPerlMatch(regex.MatchBuffer, line, 0, ref fragment, cancellationToken).Success;
                    if (matched)
                        return true;
                }
                return false;
            }

            var utf8Line = content;
            var matchOptions = PcreMatchOptions.None;

            bool Matches(PcreMatchBuffer8Bit matchBuffer)
            {
                try
                {
                    return MatchWithJitFallback(matchBuffer, utf8Line.Span, 0, matchOptions, callout: null).Success;
                }
                catch (PcreMatchException ex) when (IsMalformedUtf8(ex.ErrorCode))
                {
                    utf8Line = NormalizeMalformedUtf8(utf8Line, _decodedMemory, _normalizedOutput);
                    return MatchWithJitFallback(
                        matchBuffer, utf8Line.Span, 0, PcreMatchOptions.NoUtfCheck, callout: null).Success;
                }
            }

            for (var index = 0; index < _compiledRegexes.Count; index++)
            {
                var regex = _compiledRegexes[index];
                if (Matches(regex.MatchBuffer))
                {
                    return true;
                }

                matchOptions = PcreMatchOptions.NoUtfCheck;
            }

            return false;
        }

        private static PcreRefMatch8Bit MatchWithJitFallback(
            PcreMatchBuffer8Bit matchBuffer,
            ReadOnlySpan<byte> subject,
            int startIndex,
            PcreMatchOptions options,
            PcreRefCalloutFunc8Bit? callout)
        {
            try
            {
                return matchBuffer.Match(subject, startIndex, options, callout);
            }
            catch (PcreMatchException ex) when (ex.ErrorCode == PcreErrorCode.JitStackLimit)
            {
                // Ordinary repeated groups can fill JIT's fixed stack. The same buffer
                // retains its work limit when retrying once with the interpreter.
                return matchBuffer.Match(subject, startIndex, options | PcreMatchOptions.NoJit, callout);
            }
        }

        private static bool IsMalformedUtf8(PcreErrorCode errorCode)
        {
            var code = (int)errorCode;
            return code >= (int)PcreErrorCode.Utf8Err21
                && code <= (int)PcreErrorCode.Utf8Err1;
        }

        private static ReadOnlyMemory<byte> NormalizeMalformedUtf8(ReadOnlyMemory<byte> text, MemoryCapacity decodedMemory, ByteMemoryBuilder output)
        {
            // Admit the worst-case UTF-16 length before invoking replacement fallback,
            // which can itself allocate while counting characters in malformed input.
            decodedMemory.Resize((long)sizeof(char) * text.Length);
            var decoded = Encoding.UTF8.GetString(text.Span);
            output.Truncate(0);
            var encoded = output.AppendSpan(Encoding.UTF8.GetByteCount(decoded));
            Encoding.UTF8.GetBytes(decoded.AsSpan(), encoded);
            return output.ToMemory();
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _decodedMemory.Dispose();
            _normalizedOutput.Dispose();
            foreach (var matcher in _compiledRegexes)
            {
                matcher.Dispose();
            }

            foreach (var matcher in _compiledPcreRegexes)
            {
                matcher.Dispose();
            }
        }

        private readonly record struct OnlyMatchCandidate(int Index, int Length)
        {
            public static OnlyMatchCandidate None => new(-1, 0);

            public bool Success => Index >= 0;
        }

        private readonly record struct Utf8Fragment(int Start, int End);

        private static Utf8Fragment ReadUtf8Fragment(ReadOnlySpan<byte> line, int offset,
            CancellationToken cancellationToken)
        {
            var start = -1;
            var checkpoint = offset;
            while (offset < line.Length)
            {
                if (offset >= checkpoint)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    checkpoint = offset + Math.Min(4096, line.Length - offset);
                }

                if (Rune.DecodeFromUtf8(line[offset..], out _, out var consumed) == OperationStatus.Done)
                {
                    if (start < 0)
                        start = offset;
                }
                else if (start >= 0 || line[offset] is >= 0xC2 and <= 0xFD)
                {
                    // GNU grep 3.11 also tries an empty fragment at a failed
                    // multibyte lead, including the legacy UTF-8 lead bytes.
                    break;
                }

                offset += consumed;
            }

            return new Utf8Fragment(start < 0 ? offset : start, offset);
        }

        private static OnlyMatchCandidate FindPerlMatch(PcreMatchBuffer8Bit buffer, ReadOnlySpan<byte> line,
            int startIndex, ref Utf8Fragment fragment, CancellationToken cancellationToken)
        {
            // GNU grep restarts matching across encoding errors. Preserve the real
            // line boundaries for ^ and $, and retain the fragment for later matches.
            while (startIndex <= line.Length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (startIndex > fragment.End)
                    fragment = ReadUtf8Fragment(line, startIndex, cancellationToken);
                startIndex = Math.Max(startIndex, fragment.Start);
                var subjectStart = fragment.Start;

                // A previous \C can end inside a scalar. Restart the subject past
                // its continuation bytes for this attempt and retain the original
                // fragment for lookbehinds on later attempts.
                if (startIndex < fragment.End && (line[startIndex] & 0xC0) == 0x80)
                {
                    do
                        startIndex++;
                    while (startIndex < fragment.End && (line[startIndex] & 0xC0) == 0x80);
                    subjectStart = startIndex;
                    if (startIndex == fragment.End && fragment.End < line.Length)
                    {
                        startIndex++;
                        continue;
                    }
                }

                var options = PcreMatchOptions.NoUtfCheck;
                if (subjectStart > 0)
                    options |= PcreMatchOptions.NotBol;
                if (fragment.End < line.Length && fragment.Start < fragment.End)
                    options |= PcreMatchOptions.NotEol;
                var match = MatchWithJitFallback(buffer, line[subjectStart..fragment.End],
                    startIndex - subjectStart, options, callout: null);
                if (match.Success)
                    return new OnlyMatchCandidate(subjectStart + match.Index, match.Length);
                if (fragment.End == line.Length)
                    break;
                startIndex = fragment.End + 1;
            }

            return OnlyMatchCandidate.None;
        }

        private readonly record struct OnlyMatchHeapEntry(
            OnlyMatchCandidate Candidate,
            int PatternIndex,
            bool IsPcre,
            int Order,
            Utf8Fragment Fragment) : IComparable<OnlyMatchHeapEntry>
        {
            public int CompareTo(OnlyMatchHeapEntry other)
            {
                var indexComparison = Candidate.Index.CompareTo(other.Candidate.Index);
                if (indexComparison != 0)
                    return indexComparison;

                var lengthComparison = other.Candidate.Length.CompareTo(Candidate.Length);
                return lengthComparison != 0
                    ? lengthComparison
                    : Order.CompareTo(other.Order);
            }
        }

        private sealed class PosixRegexMatcher : IDisposable
        {
            private readonly string _netPattern;
            private readonly PcreOptions _pcreOptions;
            private readonly IMemoryBudget _memoryBudget;
            private LongestMatchCallout? _longestMatchCallout;
            private PcreMatchBuffer8Bit? _backtrackingLongestMatchBuffer;
            private bool _backtrackingLongestRegexInitialized;

            public PosixRegexMatcher(
                string netPattern,
                PcreOptions pcreOptions,
                bool needsOnlyMatchExtraction,
                IMemoryBudget memoryBudget)
            {
                _netPattern = netPattern;
                _memoryBudget = memoryBudget;
                // JIT handles long scans without spending the backtracking budget per byte.
                // Both match buffers retain the same work limit, including longest extraction.
                _pcreOptions = pcreOptions | PcreOptions.Compiled;
                var regex = Compile(netPattern, _pcreOptions);
                memoryBudget.Reserve(PcreNetUnixRegexEngine.WorkspaceBytes);
                MatchBuffer = regex.CreateMatchBuffer(PosixMatchSettings);
                _backtrackingLongestRegexInitialized = !needsOnlyMatchExtraction;
            }

            // The input reader splits on LF. A CR is ordinary input, including next to a word boundary.
            private static PcreRegexUtf8 Compile(string pattern, PcreOptions options) =>
                new(pattern, new PcreRegexSettings { NewLine = PcreNewLine.Lf, Options = options });

            public PcreMatchBuffer8Bit MatchBuffer { get; }

            public LongestMatchCallout? MatchCallout => _longestMatchCallout;

            public PcreMatchBuffer8Bit? GetBacktrackingLongestMatchBuffer()
            {
                if (_backtrackingLongestRegexInitialized)
                {
                    return _backtrackingLongestMatchBuffer;
                }

                _backtrackingLongestRegexInitialized = true;
                try
                {
                    var regex = Compile(
                        $"(?:{_netPattern})(?C1)",
                        // Match-time anchoring bypasses JIT, so compile this anchored search.
                        _pcreOptions | PcreOptions.Anchored);
                    _memoryBudget.Reserve(PcreNetUnixRegexEngine.WorkspaceBytes);
                    _backtrackingLongestMatchBuffer = regex.CreateMatchBuffer(PosixMatchSettings);
                    _longestMatchCallout = new LongestMatchCallout();
                }
                catch (PcrePatternException)
                {
                    // The bounded primary matcher remains available when the callout form is rejected.
                }

                return _backtrackingLongestMatchBuffer;
            }

            public void Dispose()
            {
                MatchBuffer.Dispose();
                _backtrackingLongestMatchBuffer?.Dispose();
            }

            public sealed class LongestMatchCallout
            {
                public LongestMatchCallout()
                {
                    Callback = RecordEndpoint;
                }

                public PcreRefCalloutFunc8Bit Callback { get; }

                public int LongestEnd { get; set; }

                private PcreCalloutResult RecordEndpoint(PcreRefCallout8Bit callout)
                {
                    LongestEnd = Math.Max(LongestEnd, callout.CurrentOffset);
                    return PcreCalloutResult.Fail;
                }
            }
        }

        private sealed class PcreRegexMatcher : IDisposable
        {
            public PcreRegexMatcher(string pattern, PcreRegexSettings settings, IMemoryBudget memoryBudget)
            {
                var regex = new PcreRegexUtf8(pattern, settings);
                memoryBudget.Reserve(PcreNetUnixRegexEngine.WorkspaceBytes);
                MatchBuffer = regex.CreateMatchBuffer(PerlMatchSettings);
            }

            public PcreMatchBuffer8Bit MatchBuffer { get; }

            public void Dispose() => MatchBuffer.Dispose();
        }

        private sealed class OnlyMatchCursor(PatternSet patternSet) : IGrepMatches
        {
            private ReadOnlyMemory<byte> _lineBytes;
            private CancellationToken _cancellationToken;
            private PooledMinHeap<OnlyMatchHeapEntry> _candidates;

            public void Start(ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
            {
                IsMatch = false;
                _cancellationToken = cancellationToken;
                var line = content.Span;
                _lineBytes = content;
                var firstFragment = default(Utf8Fragment);
                if (patternSet._compiledPcreRegexes.Count > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    firstFragment = Utf8.IsValid(line) ? new Utf8Fragment(0, line.Length)
                        : ReadUtf8Fragment(line, 0, cancellationToken);
                }

                _candidates = new PooledMinHeap<OnlyMatchHeapEntry>();
                try
                {
                    var order = 0;
                    var pcreMatchOptions = PcreMatchOptions.None;
                    for (var patternIndex = 0;
                         patternIndex < patternSet._compiledPcreRegexes.Count;
                         patternIndex++)
                    {
                        var matcher = patternSet._compiledPcreRegexes[patternIndex];
                        var fragment = firstFragment;
                        var candidate = FindPcreCandidate(matcher, startIndex: 0, ref fragment);
                        if (candidate.Success)
                        {
                            _candidates.AddUnordered(new OnlyMatchHeapEntry(
                                candidate,
                                patternIndex,
                                IsPcre: true,
                                order,
                                fragment));
                        }

                        order++;
                    }

                    for (var patternIndex = 0;
                         patternIndex < patternSet._compiledRegexes.Count;
                         patternIndex++)
                    {
                        var matcher = patternSet._compiledRegexes[patternIndex];
                        OnlyMatchCandidate candidate;
                        try
                        {
                            candidate = FindPosixCandidate(
                                matcher,
                                startIndex: 0,
                                pcreMatchOptions);
                        }
                        catch (PcreMatchException ex) when (IsMalformedUtf8(ex.ErrorCode))
                        {
                            _lineBytes = NormalizeMalformedUtf8(_lineBytes, patternSet._decodedMemory, patternSet._normalizedOutput);
                            candidate = FindPosixCandidate(
                                matcher,
                                startIndex: 0,
                                PcreMatchOptions.NoUtfCheck);
                        }

                        pcreMatchOptions = PcreMatchOptions.NoUtfCheck;
                        if (candidate.Success)
                        {
                            _candidates.AddUnordered(new OnlyMatchHeapEntry(
                                candidate,
                                patternIndex,
                                IsPcre: false,
                                order,
                                default));
                        }

                        order++;
                    }

                    _candidates.Heapify();
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }

            public bool IsMatch { get; private set; }

            public bool TryGetNext(out ReadOnlyMemory<byte> match)
            {
                try
                {
                    return MoveNext(out match);
                }
                catch (PcreMatchException ex)
                {
                    throw new UnixSearchRegexException(ex.Message, ex);
                }
            }

            private bool MoveNext(out ReadOnlyMemory<byte> match)
            {
                if (_candidates.Count == 0)
                {
                    match = default;
                    return false;
                }

                var selected = _candidates.Dequeue();
                var selectedCandidate = selected.Candidate;
                match = _lineBytes.Slice(
                    selectedCandidate.Index,
                    selectedCandidate.Length);
                var outputOffset = selectedCandidate.Index + selectedCandidate.Length;
                AdvanceAndPush(selected, outputOffset);

                while (_candidates.Count > 0
                       && _candidates.Peek().Candidate.Index < outputOffset)
                {
                    var overlapping = _candidates.Dequeue();
                    AdvanceAndPush(overlapping, outputOffset);
                }

                return true;
            }

            public void Dispose()
            {
                _lineBytes = default;
                _cancellationToken = default;
                _candidates.Dispose();
            }

            private OnlyMatchCandidate FindPcreCandidate(
                PcreRegexMatcher matcher,
                int startIndex,
                ref Utf8Fragment fragment)
            {
                var line = _lineBytes.Span;
                var buffer = matcher.MatchBuffer;
                while (startIndex <= line.Length)
                {
                    var candidate = FindPerlMatch(buffer, line, startIndex, ref fragment, _cancellationToken);
                    if (!candidate.Success)
                        return OnlyMatchCandidate.None;

                    IsMatch = true;
                    if (candidate.Length > 0)
                        return candidate;

                    startIndex = AdvanceAfterEmptyMatch(line, candidate.Index);
                }

                return OnlyMatchCandidate.None;
            }

            private OnlyMatchCandidate FindPosixCandidate(
                PosixRegexMatcher regex,
                int startIndex,
                PcreMatchOptions matchOptions)
            {
                var lineBytes = _lineBytes;
                while (startIndex <= lineBytes.Length)
                {
                    if (!TryMatchLongest(startIndex, out var candidate))
                    {
                        return OnlyMatchCandidate.None;
                    }

                    IsMatch = true;
                    if (candidate.Length > 0)
                    {
                        return candidate;
                    }

                    startIndex = AdvanceAfterEmptyMatch(lineBytes.Span, candidate.Index);
                }

                return OnlyMatchCandidate.None;

                bool TryMatchLongest(
                    int candidateStartIndex,
                    out OnlyMatchCandidate candidate)
                {
                    var fallback = MatchWithJitFallback(
                        regex.MatchBuffer,
                        lineBytes.Span,
                        candidateStartIndex,
                        matchOptions,
                        callout: null);
                    matchOptions = PcreMatchOptions.NoUtfCheck;
                    if (!fallback.Success)
                    {
                        candidate = OnlyMatchCandidate.None;
                        return false;
                    }

                    var longestEnd = fallback.Index + fallback.Length;
                    if (regex.GetBacktrackingLongestMatchBuffer() is { } backtrackingMatchBuffer
                        && regex.MatchCallout is { } callout)
                    {
                        callout.LongestEnd = longestEnd;
                        _ = MatchWithJitFallback(
                            backtrackingMatchBuffer,
                            lineBytes.Span,
                            fallback.Index,
                            PcreMatchOptions.NoUtfCheck,
                            callout.Callback);
                        longestEnd = callout.LongestEnd;
                    }

                    candidate = new OnlyMatchCandidate(fallback.Index, longestEnd - fallback.Index);
                    return true;
                }

            }

            private static int AdvanceAfterEmptyMatch(ReadOnlySpan<byte> text, int matchIndex)
            {
                if (matchIndex >= text.Length)
                {
                    return text.Length + 1;
                }

                _ = Rune.DecodeFromUtf8(text[matchIndex..], out _, out var bytesConsumed);
                return matchIndex + bytesConsumed;
            }

            private void AdvanceAndPush(OnlyMatchHeapEntry entry, int startIndex)
            {
                var fragment = entry.Fragment;
                var candidate = entry.IsPcre
                    ? FindPcreCandidate(
                        patternSet._compiledPcreRegexes[entry.PatternIndex],
                        startIndex, ref fragment)
                    : FindPosixCandidate(
                        patternSet._compiledRegexes[entry.PatternIndex],
                        startIndex,
                        PcreMatchOptions.NoUtfCheck);
                if (candidate.Success)
                {
                    _candidates.Enqueue(entry with { Candidate = candidate, Fragment = fragment });
                }
            }
        }
    }

    /// <summary>Maintains a pooled min-heap without allocating one queue object per input line.</summary>
    private struct PooledMinHeap<T> : IDisposable
        where T : struct, IComparable<T>
    {
        private T[] _items;
        private int _count;
        private bool _disposed;

        public PooledMinHeap()
        {
            _items = Array.Empty<T>();
            _count = 0;
            _disposed = false;
        }

        public readonly int Count => _count;

        public readonly T Peek() => _items[0];

        public void AddUnordered(T item)
        {
            if (_items.Length == _count)
            {
                var newItems = ArrayPool<T>.Shared.Rent(Math.Max(4, _items.Length * 2));
                _items.AsSpan(0, _count).CopyTo(newItems);
                if (_items.Length > 0)
                {
                    ArrayPool<T>.Shared.Return(
                        _items,
                        clearArray: RuntimeHelpers.IsReferenceOrContainsReferences<T>());
                }

                _items = newItems;
            }

            _items[_count++] = item;
        }

        public void Heapify()
        {
            for (var index = _count / 2 - 1; index >= 0; index--)
            {
                SiftDown(index);
            }
        }

        public T Dequeue()
        {
            var result = _items[0];
            _count--;
            if (_count > 0)
            {
                _items[0] = _items[_count];
                SiftDown(0);
            }

            return result;
        }

        public void Enqueue(T item)
        {
            var index = _count;
            AddUnordered(item);
            while (index > 0)
            {
                var parentIndex = (index - 1) / 2;
                var parent = _items[parentIndex];
                if (item.CompareTo(parent) >= 0)
                    break;

                _items[index] = parent;
                index = parentIndex;
            }

            _items[index] = item;
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            if (_items.Length > 0)
            {
                ArrayPool<T>.Shared.Return(
                    _items,
                    clearArray: RuntimeHelpers.IsReferenceOrContainsReferences<T>());
                _items = Array.Empty<T>();
            }
        }

        private void SiftDown(int index)
        {
            var item = _items[index];
            var firstLeafIndex = _count / 2;
            while (index < firstLeafIndex)
            {
                var childIndex = index * 2 + 1;
                var rightChildIndex = childIndex + 1;
                if (rightChildIndex < _count
                    && _items[rightChildIndex].CompareTo(_items[childIndex]) < 0)
                {
                    childIndex = rightChildIndex;
                }

                if (_items[childIndex].CompareTo(item) >= 0)
                    break;

                _items[index] = _items[childIndex];
                index = childIndex;
            }

            _items[index] = item;
        }
    }
}
