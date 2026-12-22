using System;
using System.Buffers;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;

namespace Lokad.UnixTools.Tools;

internal enum LiteralBoundary { None, Word, Record, Line, CrlfLine }

internal static class LiteralBoundaries
{
    // Test candidates before applying pattern priority, including in multiline mode.
    public static bool AcceptsLineBoundary(LiteralBoundary boundary, ReadOnlySpan<byte> content, int start, int end)
    {
        if (boundary is not (LiteralBoundary.Line or LiteralBoundary.CrlfLine))
            return true;
        var crlf = boundary == LiteralBoundary.CrlfLine;
        return (start == 0 || content[start - 1] == '\n' ||
                crlf && content[start - 1] == '\r' && (start == content.Length || content[start] != '\n'))
            && (end == content.Length || content[end] == '\n' && (!crlf || end == 0 || content[end - 1] != '\r')
                || crlf && content[end] == '\r');
    }
}

internal enum LiteralSyntax { Grep, Ripgrep }

/// <summary>
/// Searches Unicode literals with optional case folding and whole-word assertions.
/// Unicode scalars drive the automaton; a bounded ring retains original byte offsets.
/// </summary>
internal sealed partial class UnicodeFixedMatcher : IDisposable
{
    private const int CancellationPollingInterval = 4_096;
    private readonly AhoCorasickNode[] _nodes;
    private readonly AhoCorasickEdge<int>[] _edges;
    private readonly AhoCorasickTerminalPattern[] _terminalPatterns;
    private readonly int _maximumPatternRuneLength;
    private readonly int _emptyTerminalIndex;
    private readonly LiteralSyntax _syntax;
    private readonly bool _ignoreCase;
    private readonly LiteralBoundary _boundary;
    private int[] _recentByteStarts = [];
    private AhoCorasickPendingStorage<PendingValue> _pendingStorage;

    public IEnumerable<MatchSpan> EnumerateMatches(
        ReadOnlyMemory<byte> content,
        CancellationToken cancellationToken,
        Func<MatchStartLimit> getLimit,
        Action<int>? scanProgress)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var recentCapacity = Math.Max(1, Math.Min(content.Length, _maximumPatternRuneLength));
        if (_recentByteStarts.Length < recentCapacity
            || _recentByteStarts.Length > Math.Max(256L, (long)recentCapacity * 2))
        {
            if (_recentByteStarts.Length > 0)
                ArrayPool<int>.Shared.Return(_recentByteStarts);
            _recentByteStarts = [];
            _recentByteStarts = ArrayPool<int>.Shared.Rent(recentCapacity);
        }
        var recentByteStarts = _recentByteStarts;
        _pendingStorage.Reset(
            Math.Min(content.Length, _maximumPatternRuneLength) + 1,
            _terminalPatterns,
            cancellationToken);

        var scanByteOffset = 0;
        var scanRuneIndex = -1;
        var recentSlot = 0;
        var nextAllowedStart = 0;
        var nodeIndex = 0;
        var lastStart = Math.Min(content.Length, getLimit().InclusiveOffset);
        if (_emptyTerminalIndex >= 0)
            AddCandidate(0, 0, 0, _emptyTerminalIndex);

        while (nextAllowedStart <= lastStart)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_pendingStorage.TryPeek(out var startRune, out var candidate))
            {
                if (candidate.StartByte < nextAllowedStart)
                {
                    _pendingStorage.Remove(startRune);
                    continue;
                }

                var unresolvedLength = candidate.StartByte == nextAllowedStart && _syntax == LiteralSyntax.Ripgrep
                    ? _terminalPatterns[candidate.TerminalIndex].MaximumEarlierLength
                    : _maximumPatternRuneLength;
                if (scanByteOffset == content.Length
                    || scanRuneIndex >= (long)startRune + unresolvedLength - 1)
                {
                    if (candidate.StartByte > lastStart)
                        yield break;
                    _pendingStorage.Remove(startRune);
                    nextAllowedStart = Math.Max(candidate.StartByte + 1, candidate.EndByte);
                    yield return new MatchSpan(candidate.StartByte, candidate.EndByte - candidate.StartByte);
                    lastStart = Math.Min(content.Length, getLimit().InclusiveOffset);
                    if (_syntax == LiteralSyntax.Ripgrep && _boundary == LiteralBoundary.None && candidate.StartByte == candidate.EndByte && candidate.StartByte < content.Length)
                    {
                        DecodeUnit(content.Span[candidate.StartByte..], out var width);
                        while (nextAllowedStart < candidate.StartByte + width && nextAllowedStart <= lastStart)
                        {
                            yield return new MatchSpan(nextAllowedStart++, 0);
                            lastStart = Math.Min(content.Length, getLimit().InclusiveOffset);
                        }
                    }
                    continue;
                }
            }

            // A folded scalar can occupy up to four input bytes. Keep enough
            // lookahead for every allowed start and use full input for word checks.
            // Retain later candidates in case an inverted search extends its limit.
            if (scanByteOffset == content.Length
                || scanByteOffset >= (long)lastStart + 4L * _maximumPatternRuneLength)
                yield break;

            var value = DecodeUnit(content.Span[scanByteOffset..], out var bytesConsumed);
            scanRuneIndex++;
            var currentRecentSlot = recentSlot;
            recentByteStarts[currentRecentSlot] = scanByteOffset;
            if (++recentSlot == recentByteStarts.Length)
                recentSlot = 0;
            scanByteOffset += bytesConsumed;
            if ((scanRuneIndex + 1) % CancellationPollingInterval == 0)
                scanProgress?.Invoke(scanByteOffset);
            var target = 0;
            while (!AhoCorasickAutomaton.TryGetTarget(_nodes[nodeIndex], _edges, value, out target))
            {
                if (nodeIndex == 0)
                {
                    target = 0;
                    break;
                }
                nodeIndex = _nodes[nodeIndex].Failure;
            }
            nodeIndex = target;
            var currentNode = _nodes[nodeIndex];
            if (currentNode.TerminalIndex >= 0)
                EvaluateTerminal(currentNode.TerminalIndex);
            for (var outputNode = currentNode.OutputLink;
                 outputNode >= 0;
                 outputNode = _nodes[outputNode].OutputLink)
            {
                EvaluateTerminal(_nodes[outputNode].TerminalIndex);
            }
            if (_emptyTerminalIndex >= 0)
                AddCandidate(scanRuneIndex + 1, scanByteOffset, scanByteOffset, _emptyTerminalIndex);

            void EvaluateTerminal(int terminalIndex)
            {
                var terminal = _terminalPatterns[terminalIndex];
                var startSlot = currentRecentSlot - terminal.Length + 1;
                if (startSlot < 0)
                    startSlot += recentByteStarts.Length;
                AddCandidate(scanRuneIndex - terminal.Length + 1,
                    recentByteStarts[startSlot], scanByteOffset, terminalIndex);
            }
        }

        void AddCandidate(int startRune, int startByte, int endByte, int terminalIndex)
        {
            if (startByte < nextAllowedStart
                || _boundary == LiteralBoundary.Record && (startByte != 0 || endByte != content.Length)
                || !LiteralBoundaries.AcceptsLineBoundary(_boundary, content.Span, startByte, endByte)
                || _boundary == LiteralBoundary.Word && !IsWholeWord(content.Span, startByte, endByte))
                return;
            _pendingStorage.AddOrUpdateMinimum(startRune, new PendingValue(startByte, endByte, terminalIndex));

            bool IsWholeWord(ReadOnlySpan<byte> source, int start, int end) =>
                (start == 0
                 || (Rune.DecodeLastFromUtf8(source[..start], out var before, out _) == OperationStatus.Done
                     ? !IsWordRune(before) : _syntax == LiteralSyntax.Grep))
                && (end == source.Length
                    || (Rune.DecodeFromUtf8(source[end..], out var after, out _) == OperationStatus.Done
                        ? !IsWordRune(after) : _syntax == LiteralSyntax.Grep));

            bool IsWordRune(Rune rune) => _syntax == LiteralSyntax.Grep
                ? rune.Value == '_' || Rune.IsLetterOrDigit(rune) || Rune.GetUnicodeCategory(rune) == UnicodeCategory.LetterNumber
                : rune.Value is 0x200C or 0x200D
                || Rune.GetUnicodeCategory(rune) is
                    UnicodeCategory.UppercaseLetter
                    or UnicodeCategory.LowercaseLetter
                    or UnicodeCategory.TitlecaseLetter
                    or UnicodeCategory.ModifierLetter
                    or UnicodeCategory.OtherLetter
                    or UnicodeCategory.LetterNumber
                    or UnicodeCategory.NonSpacingMark
                    or UnicodeCategory.SpacingCombiningMark
                    or UnicodeCategory.EnclosingMark
                    or UnicodeCategory.DecimalDigitNumber
                    or UnicodeCategory.ConnectorPunctuation;
        }
    }

    private int DecodeUnit(ReadOnlySpan<byte> source, out int bytesConsumed)
    {
        if (Rune.DecodeFromUtf8(source, out var rune, out bytesConsumed) != OperationStatus.Done)
        {
            // Keep malformed literal bytes distinct from all Unicode scalars.
            bytesConsumed = 1;
            return 0x110000 + source[0];
        }
        if (!_ignoreCase)
            return rune.Value;
        if (_syntax == LiteralSyntax.Grep)
        {
            // GNU grep in C.UTF-8 uses uppercase equivalents. Invariant .NET
            // casing leaves dotless i unchanged on some platforms.
            return rune.Value == 0x131 ? 'I' : Rune.ToUpperInvariant(rune).Value;
        }
        return FoldSimpleCase(rune).Value;

        static Rune FoldSimpleCase(Rune rune)
        {
            // Keep Unicode 16 C+S exceptions canonical across platform casing tables.
            var value = rune.Value;
            if (value is >= 'a' and <= 'z')
                return new Rune(value - ('a' - 'A'));
            if (value < 0x80)
                return rune;
            if (value is >= 0x10D50 and <= 0x10D65)
                return new Rune(value + 0x20);
            if (value is >= 0x10D70 and <= 0x10D85)
                return rune;

            return value switch
            {
                0x1C89 or 0x1C8A => new Rune(0x1C8A),
                0x1FD3 or 0x0390 => new Rune(0x0390),
                0x1FE3 or 0x03B0 => new Rune(0x03B0),
                0xA7CB or 0x0264 => new Rune(0x0264),
                0xA7CC or 0xA7CD => new Rune(0xA7CD),
                0xA7DA or 0xA7DB => new Rune(0xA7DB),
                0xA7DC or 0x019B => new Rune(0x019B),
                0xFB05 or 0xFB06 => new Rune(0xFB06),
                _ => Rune.ToUpperInvariant(Rune.ToLowerInvariant(rune))
            };
        }
    }

    public void Dispose()
    {
        if (_recentByteStarts.Length > 0)
        {
            ArrayPool<int>.Shared.Return(_recentByteStarts);
            _recentByteStarts = [];
        }
        _pendingStorage.Dispose();
    }

    private readonly record struct PendingValue(
        int StartByte, int EndByte, int TerminalIndex) : IAhoCorasickPendingValue;
}
