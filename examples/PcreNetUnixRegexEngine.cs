using System;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Threading;
using Lokad.UnixTools.Hosting.Memory;
using PCRE;

namespace Lokad.UnixTools.Examples;

/// <summary>Sample PCRE.NET provider for the regex syntax supported by UnixTools.</summary>
public sealed class PcreNetUnixRegexEngine : IUnixCaseInsensitiveRegexEngine, IUnixSedRegexEngine
{
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
    internal const uint HeapLimitKiB = 512;
    internal const long WorkspaceBytes = 2L * HeapLimitKiB * 1024;
    private static readonly PcreMatchSettings MatchSettings = new() { MatchLimit = 100_000, HeapLimit = HeapLimitKiB };

    /// <summary>The shared stateless provider.</summary>
    public static PcreNetUnixRegexEngine Instance { get; } = new();

    /// <inheritdoc />
    public bool TryCompile(ReadOnlySpan<byte> pattern, UnixRegexSyntax syntax, UnixRegexTextMode textMode,
        bool dotMatchesNewline, IMemoryBudget memoryBudget,
        CancellationToken cancellationToken, [NotNullWhen(true)] out IUnixCompiledRegex? compiledPattern) =>
        TryCompileCore(pattern, syntax, textMode, dotMatchesNewline, false, default, memoryBudget, cancellationToken, out compiledPattern);

    /// <inheritdoc />
    public bool TryCompileIgnoreCase(ReadOnlySpan<byte> pattern, UnixRegexSyntax syntax, UnixRegexTextMode textMode,
        bool dotMatchesNewline, IMemoryBudget memoryBudget,
        CancellationToken cancellationToken, [NotNullWhen(true)] out IUnixCompiledRegex? compiledPattern) =>
        TryCompileCore(pattern, syntax, textMode, dotMatchesNewline, true, default, memoryBudget, cancellationToken, out compiledPattern);

    /// <inheritdoc />
    public bool TryCompileSed(ReadOnlySpan<byte> pattern, UnixRegexSyntax syntax, UnixRegexTextMode textMode,
        SedRegexOptions options, IMemoryBudget memoryBudget,
        CancellationToken cancellationToken, [NotNullWhen(true)] out IUnixCompiledRegex? compiledPattern) =>
        TryCompileCore(pattern, syntax, textMode, !options.Multiline, options.IgnoreCase,
            new PosixRegexDialect.Options(true, textMode == UnixRegexTextMode.Bytes, options.Multiline),
            memoryBudget, cancellationToken, out compiledPattern);

    private static bool TryCompileCore(ReadOnlySpan<byte> pattern, UnixRegexSyntax syntax, UnixRegexTextMode textMode,
        bool dotMatchesNewline, bool ignoreCase, PosixRegexDialect.Options dialect, IMemoryBudget memoryBudget,
        CancellationToken cancellationToken, [NotNullWhen(true)] out IUnixCompiledRegex? compiledPattern)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var workspace = memoryBudget.Reserve(WorkspaceBytes);
        var transferred = false;
        try
        {
            var encoding = textMode == UnixRegexTextMode.Utf8 ? StrictUtf8 : Encoding.Latin1;
            var decoded = encoding.GetString(pattern);
            bool alternatives;
            var translated = syntax == UnixRegexSyntax.Extended
                ? PosixRegexDialect.TranslateEreToNet(decoded, dialect, out alternatives)
                : PosixRegexDialect.TranslateBreToNet(decoded, dialect, out alternatives);
            // PCRE normally accepts the first successful alternative. A final
            // callout lets VisitMatches explore the remaining alternatives at
            // the same leftmost position without slicing away anchor context.
            if (alternatives)
                translated = "(?:" + translated + ")(?C)";
            var options = dotMatchesNewline ? PcreOptions.Singleline | PcreOptions.DollarEndOnly : PcreOptions.None;
            if (dialect.Multiline)
                options |= PcreOptions.MultiLine | PcreOptions.AltCircumflex;
            if (ignoreCase)
                options |= PcreOptions.IgnoreCase;
            if (textMode == UnixRegexTextMode.Utf8)
                options |= PcreOptions.MatchInvalidUtf;
            var regex = new PcreRegex8Bit(encoding.GetBytes(translated), encoding,
                new PcreRegexSettings { NewLine = PcreNewLine.Lf, Options = options });
            cancellationToken.ThrowIfCancellationRequested();
            var literal = !ignoreCase && pattern.Length is > 0 and <= 32 &&
                pattern.IndexOfAnyExcept("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_ "u8) < 0
                ? pattern.ToArray() : null;
            compiledPattern = new CompiledPattern(regex.CreateMatchBuffer(MatchSettings), workspace, alternatives,
                textMode, dialect.GnuEscapes && textMode == UnixRegexTextMode.Utf8, literal,
                decoded.Contains(@"\B") || decoded.Contains(@"\`") || decoded.Contains(@"\'"));
            transferred = true;
            return true;
        }
        catch (Exception e) when (e is PcrePatternException or DecoderFallbackException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            compiledPattern = null;
            return false;
        }
        finally
        {
            if (!transferred)
                workspace.Dispose();
        }
    }

    private static bool IsMatchLimit(PcreMatchException exception) =>
        exception.ErrorCode is PcreErrorCode.MatchLimit or PcreErrorCode.DepthLimit or PcreErrorCode.HeapLimit;

    private sealed class CompiledPattern(PcreMatchBuffer8Bit buffer, IMemoryReservation workspace,
        bool alternatives, UnixRegexTextMode mode, bool sedUtf8, byte[]? literal, bool hasBoundaryAssertion) : IUnixCompiledRegex
    {
        private UnixRegexCapture[]? _empty;

        public bool IsMatch(ReadOnlySpan<byte> subject, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (literal != null && subject.Length <= 65536)
                return subject.IndexOf(literal) >= 0;
            try
            {
                var matched = sedUtf8 ? FindMatch(subject, 0).Success : buffer.IsMatch(subject);
                cancellationToken.ThrowIfCancellationRequested();
                return matched;
            }
            catch (PcreMatchException exception) when (IsMatchLimit(exception))
            {
                throw new UnixRegexMatchLimitException();
            }
        }

        // MatchInvalidUtf skips the empty final segment after malformed bytes.
        // Retry at the true end, retaining the whole subject for anchors and captures.
        private PcreRefMatch8Bit FindMatch(ReadOnlySpan<byte> subject, int offset)
        {
            var match = buffer.Match(subject, offset);
            if (!match.Success && sedUtf8 && offset < subject.Length && subject[^1] >= 128 &&
                Rune.DecodeLastFromUtf8(subject, out _, out _) != System.Buffers.OperationStatus.Done)
                return buffer.Match(subject, subject.Length, PcreMatchOptions.Anchored);
            return match;
        }

        public void VisitMatches<TState>(ReadOnlyMemory<byte> subject, ref TState state,
            UnixRegexMatchVisitor<TState> visitor, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Span<UnixRegexCapture> captures = stackalloc UnixRegexCapture[10];
            if (literal != null && subject.Length <= 65536)
            {
                // A validated, nonempty ASCII literal cannot split a UTF-8 scalar or
                // introduce a capture group. Report non-overlapping byte ranges directly.
                var index = subject.Span.IndexOf(literal);
                if (index < 0)
                    return;
                captures.Clear();
                while (true)
                {
                    captures[0] = new UnixRegexCapture(true, index, literal.Length);
                    var more = visitor(captures, ref state);
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!more)
                        return;
                    var next = index + literal.Length;
                    var offset = subject.Span[next..].IndexOf(literal);
                    if (offset < 0)
                        return;
                    index = next + offset;
                }
            }
            try
            {
                if (alternatives)
                {
                    VisitAlternatives(subject.Span, ref state, visitor, cancellationToken);
                    return;
                }
                if (sedUtf8)
                {
                    var next = 0;
                    for (var offset = 0; offset <= subject.Length;)
                    {
                        var match = FindMatch(subject.Span, offset);
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!match.Success)
                            break;
                        CopyCaptures(captures, match, match.Index, match.Length);
                        var start = match.Index;
                        var end = start + match.Length;
                        if (!VisitGap(subject.Span, next, start, ref state, visitor, cancellationToken) ||
                            !visitor(captures, ref state) || !TryAdvance(subject.Span, start, end, out offset))
                            break;
                        next = start == end ? start + 1 : end;
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    return;
                }
                foreach (var match in buffer.Matches(subject.Span))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    CopyCaptures(captures, match, match.Index, match.Length);
                    if (!visitor(captures, ref state))
                        break;
                }
                cancellationToken.ThrowIfCancellationRequested();
            }
            catch (PcreMatchException exception) when (IsMatchLimit(exception))
            {
                throw new UnixRegexMatchLimitException();
            }
        }

        private void VisitAlternatives<TState>(ReadOnlySpan<byte> subject, ref TState state,
            UnixRegexMatchVisitor<TState> visitor, CancellationToken token)
        {
            var captures = new UnixRegexCapture[10];
            var end = 0;
            var length = subject.Length;
            PcreRefCalloutFunc8Bit inspect = call =>
            {
                if (call.CurrentOffset > end)
                {
                    end = call.CurrentOffset;
                    CopyCaptures(captures, call.Match, call.StartOffset, end - call.StartOffset);
                }
                // Refuse the candidate to force backtracking. The first candidate
                // of a given length wins ties between different sets of captures.
                return end == length || token.IsCancellationRequested ? PcreCalloutResult.Pass : PcreCalloutResult.Fail;
            };
            var next = 0;
            for (var offset = 0; offset <= length;)
            {
                var match = FindMatch(subject, offset);
                token.ThrowIfCancellationRequested();
                if (!match.Success)
                    break;
                var start = match.Index;
                end = start + match.Length;
                CopyCaptures(captures, match, start, match.Length);
                if (end < length)
                    buffer.Match(subject, start, PcreMatchOptions.Anchored, inspect);
                token.ThrowIfCancellationRequested();
                if (!VisitGap(subject, next, start, ref state, visitor, token) ||
                    !visitor(captures, ref state) || !TryAdvance(subject, start, end, out offset))
                    break;
                next = start == end ? start + 1 : end;
            }
            token.ThrowIfCancellationRequested();
        }

        // GNU sed advances one byte after an empty substitution. Keep PCRE
        // on scalar boundaries, reporting unconditional empty matches at
        // skipped continuation and malformed bytes before the next match.
        private bool VisitGap<TState>(ReadOnlySpan<byte> subject, int next, int start, ref TState state,
            UnixRegexMatchVisitor<TState> visitor, CancellationToken token)
        {
            if (!sedUtf8 || next >= start || subject[next] < 128 || hasBoundaryAssertion)
                return true;
            if (_empty == null)
            {
                // Both anchors are disabled. Absolute and word assertions that
                // could succeed on an empty subject are excluded above.
                var match = buffer.Match(default, 0, PcreMatchOptions.NotBol | PcreMatchOptions.NotEol);
                _empty = match.Success ? new UnixRegexCapture[10] : [];
                if (match.Success)
                    CopyCaptures(_empty, match, 0, 0);
            }
            if (_empty.Length == 0)
                return true;
            for (var i = next; i < start; i++)
            {
                token.ThrowIfCancellationRequested();
                for (var group = 0; group < _empty.Length; group++)
                    if (_empty[group].Success)
                        _empty[group] = new UnixRegexCapture(true, i, 0);
                if (!visitor(_empty, ref state))
                    return false;
            }
            return true;
        }

        private bool TryAdvance(ReadOnlySpan<byte> subject, int start, int end, out int offset)
        {
            offset = end;
            if (start != end)
                return true;
            if (end == subject.Length)
                return false;
            // Advance over a scalar or one invalid byte. PCRE can also skip
            // continuation bytes when resuming inside malformed input.
            offset += mode == UnixRegexTextMode.Utf8 && Rune.DecodeFromUtf8(subject[end..], out _, out var size)
                == System.Buffers.OperationStatus.Done ? size : 1;
            return true;
        }

        private static void CopyCaptures(Span<UnixRegexCapture> captures, PcreRefMatch8Bit match, int start, int length)
        {
            captures.Clear();
            captures[0] = new(true, start, length);
            var groupCount = Math.Min(captures.Length - 1, match.CaptureCount);
            for (var index = 1; index <= groupCount; index++)
            {
                var group = match[index];
                if (group.Success)
                    captures[index] = new(true, group.Index, group.Length);
            }
        }

        public void Dispose()
        {
            try { buffer.Dispose(); }
            finally { workspace.Dispose(); }
        }
    }
}
