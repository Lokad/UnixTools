using System;
using System.Collections.Generic;
using System.Threading;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

/// <summary>
/// Searches a set of byte strings with one Aho-Corasick scan.
/// </summary>
internal sealed partial class FixedStringSetMatcher : IDisposable
{
    private readonly AhoCorasickNode[] _nodes;
    private readonly AhoCorasickEdge<byte>[] _edges;
    private readonly AhoCorasickTerminalPattern[] _terminalPatterns;
    private readonly int[] _rootTargets;
    private readonly int _emptyTerminalIndex;
    private readonly int _maximumPatternLength;
    private readonly bool _ignoreCase;
    private readonly bool _detectUnicodeFallback;
    private AhoCorasickPendingStorage<PendingValue> _pendingStorage;
    private ReadOnlyMemory<byte> _searchContent;
    private int _scanIndex;
    private int _nextAllowedStart;
    private int _nodeIndex;
    private LiteralBoundary _boundary;
    private bool _includeTerminalEmpty;
    private bool _terminalEmptyAdded;
    private int _unicodeFallbackStart;
    private CancellationToken _cancellationToken;
    private int _bytesBeforeCancellationCheck;

    private readonly struct ByteOnlySearchMode
    {
    }

    private readonly struct UnicodeFallbackSearchMode
    {
    }

    public bool RequiresUnicodeFallback => _unicodeFallbackStart >= 0;

    public int UnicodeFallbackStart => _unicodeFallbackStart;

    public void BeginSearch(
        ReadOnlyMemory<byte> content,
        LiteralBoundary boundary,
        bool includeTerminalEmpty,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var maximumPendingCapacity = checked((int)Math.Max(
            1L,
            Math.Min((long)content.Length + 1, (long)_maximumPatternLength + 1)));
        _pendingStorage.Reset(
            maximumPendingCapacity,
            _terminalPatterns,
            cancellationToken);

        _searchContent = content;
        _cancellationToken = cancellationToken;
        _bytesBeforeCancellationCheck = 4_096;
        _boundary = boundary;
        _includeTerminalEmpty = includeTerminalEmpty;
        _terminalEmptyAdded = false;
        _unicodeFallbackStart = -1;
        _scanIndex = -1;
        _nextAllowedStart = 0;
        _nodeIndex = 0;
        if (_emptyTerminalIndex >= 0
            && (content.Length > 0 || includeTerminalEmpty))
        {
            AddCandidate(0, _emptyTerminalIndex);
        }
    }

    public bool IsMatch(
        ReadOnlyMemory<byte> content,
        bool wordMatch,
        out int unicodeFallbackStart,
        CancellationToken cancellationToken)
    {
        return _detectUnicodeFallback
            ? IsMatch<UnicodeFallbackSearchMode>(
                content,
                wordMatch,
                out unicodeFallbackStart,
                cancellationToken)
            : IsMatch<ByteOnlySearchMode>(
                content,
                wordMatch,
                out unicodeFallbackStart,
                cancellationToken);
    }

    private bool IsMatch<TSearchMode>(
        ReadOnlyMemory<byte> content,
        bool wordMatch,
        out int unicodeFallbackStart,
        CancellationToken cancellationToken)
        where TSearchMode : struct
    {
        cancellationToken.ThrowIfCancellationRequested();
        _unicodeFallbackStart = -1;
        if (_emptyTerminalIndex >= 0)
        {
            unicodeFallbackStart = -1;
            return true;
        }

        var input = content.Span;
        var nodeIndex = 0;
        var bytesBeforeCancellationCheck = 4_096;
        for (var scanIndex = 0; scanIndex < input.Length; scanIndex++)
        {
            if (--bytesBeforeCancellationCheck == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                bytesBeforeCancellationCheck = 4_096;
            }

            var value = input[scanIndex];
            if (DetectsUnicodeFallback<TSearchMode>() && _ignoreCase && value >= 0x80)
            {
                _unicodeFallbackStart = Math.Max(0, scanIndex - _maximumPatternLength + 1);
                unicodeFallbackStart = _unicodeFallbackStart;
                return false;
            }

            nodeIndex = GetNextNode(nodeIndex, Normalize(value));
            var terminalIndex = _nodes[nodeIndex].TerminalIndex;
            if (terminalIndex >= 0
                && TerminalMatches(terminalIndex, scanIndex, input, wordMatch))
            {
                unicodeFallbackStart = -1;
                return true;
            }

            for (var outputNode = _nodes[nodeIndex].OutputLink;
                 outputNode >= 0;
                 outputNode = _nodes[outputNode].OutputLink)
            {
                terminalIndex = _nodes[outputNode].TerminalIndex;
                if (TerminalMatches(terminalIndex, scanIndex, input, wordMatch))
                {
                    unicodeFallbackStart = -1;
                    return true;
                }
            }

            if (DetectsUnicodeFallback<TSearchMode>() && _unicodeFallbackStart >= 0)
            {
                unicodeFallbackStart = _unicodeFallbackStart;
                return false;
            }
        }

        unicodeFallbackStart = -1;
        return false;

        bool TerminalMatches(
            int terminalIndex,
            int matchEndIndex,
            ReadOnlySpan<byte> searchInput,
            bool requireWordMatch)
        {
            var pattern = _terminalPatterns[terminalIndex];
            var start = matchEndIndex - pattern.Length + 1;
            var end = start + pattern.Length;
            if (!requireWordMatch)
                return true;

            if (DetectsUnicodeFallback<TSearchMode>()
                && ((start > 0 && searchInput[start - 1] >= 0x80)
                    || (end < searchInput.Length && searchInput[end] >= 0x80)))
            {
                _unicodeFallbackStart = _unicodeFallbackStart < 0
                    ? start
                    : Math.Min(_unicodeFallbackStart, start);
                return false;
            }

            return (start == 0 || !FixedStringMatcher.IsWordByte(searchInput[start - 1]))
                   && (end == searchInput.Length || !FixedStringMatcher.IsWordByte(searchInput[end]));
        }
    }

    public bool TryFindNext(MatchStartLimit limit, out int matchStart, out int matchLength)
    {
        return _detectUnicodeFallback
            ? TryFindNext<UnicodeFallbackSearchMode>(limit, out matchStart, out matchLength)
            : TryFindNext<ByteOnlySearchMode>(limit, out matchStart, out matchLength);
    }

    private bool TryFindNext<TSearchMode>(MatchStartLimit limit, out int matchStart, out int matchLength)
        where TSearchMode : struct
    {
        _cancellationToken.ThrowIfCancellationRequested();
        if (DetectsUnicodeFallback<TSearchMode>() && _unicodeFallbackStart >= 0)
        {
            matchStart = 0;
            matchLength = 0;
            return false;
        }

        var lastStart = Math.Min(_searchContent.Length, limit.InclusiveOffset);
        // Finish any literal starting within the limit without truncating word checks.
        // Keep candidates from lookahead: the caller can extend the next search's limit.
        var lastScan = Math.Min(_searchContent.Length - 1L,
            (long)lastStart + Math.Max(1, _maximumPatternLength) - 1);
        while (_nextAllowedStart <= lastStart)
        {
            DiscardCandidatesBefore(_nextAllowedStart);
            if (TryGetEarliestCandidate(out var candidate) && IsResolved(candidate))
            {
                if (candidate.Start > lastStart)
                    break;
                var candidateLength = _terminalPatterns[candidate.TerminalIndex].Length;
                if (DetectsUnicodeFallback<TSearchMode>()
                    && candidateLength == 0
                    && candidate.Start < _searchContent.Length
                    && _searchContent.Span[candidate.Start] >= 0x80)
                {
                    _unicodeFallbackStart = candidate.Start;
                    matchStart = 0;
                    matchLength = 0;
                    return false;
                }

                matchStart = candidate.Start;
                matchLength = candidateLength;
                RemoveCandidate(candidate.Start);
                _nextAllowedStart = candidateLength == 0
                    ? candidate.Start + 1
                    : candidate.Start + candidateLength;
                return true;
            }

            if (_scanIndex < lastScan)
            {
                ScanNextByte();
                if (DetectsUnicodeFallback<TSearchMode>() && _unicodeFallbackStart >= 0)
                {
                    matchStart = 0;
                    matchLength = 0;
                    return false;
                }
                continue;
            }

            if (_scanIndex + 1 < _searchContent.Length)
                break;

            if (!_terminalEmptyAdded)
            {
                _terminalEmptyAdded = true;
                if (_includeTerminalEmpty && _emptyTerminalIndex >= 0)
                    AddCandidate(_searchContent.Length, _emptyTerminalIndex);
                continue;
            }

            break;
        }

        matchStart = 0;
        matchLength = 0;
        return false;

        void ScanNextByte()
        {
            if (--_bytesBeforeCancellationCheck == 0)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                _bytesBeforeCancellationCheck = 4_096;
            }

            _scanIndex++;
            var value = _searchContent.Span[_scanIndex];
            if (DetectsUnicodeFallback<TSearchMode>() && _ignoreCase && value >= 0x80)
            {
                _unicodeFallbackStart = Math.Max(
                    _nextAllowedStart,
                    _scanIndex - _maximumPatternLength + 1);
                return;
            }

            if (_emptyTerminalIndex >= 0)
                AddCandidate(_scanIndex, _emptyTerminalIndex);

            _nodeIndex = GetNextNode(_nodeIndex, Normalize(value));

            var terminalIndex = _nodes[_nodeIndex].TerminalIndex;
            if (terminalIndex >= 0)
            {
                EvaluateTerminal(terminalIndex);
                if (DetectsUnicodeFallback<TSearchMode>() && _unicodeFallbackStart >= 0)
                    return;
            }
            for (var outputNode = _nodes[_nodeIndex].OutputLink;
                 outputNode >= 0;
                 outputNode = _nodes[outputNode].OutputLink)
            {
                EvaluateTerminal(_nodes[outputNode].TerminalIndex);
                if (DetectsUnicodeFallback<TSearchMode>() && _unicodeFallbackStart >= 0)
                    return;
            }

            void EvaluateTerminal(int matchedTerminalIndex)
            {
                var input = _searchContent.Span;
                var pattern = _terminalPatterns[matchedTerminalIndex];
                var start = _scanIndex - pattern.Length + 1;
                var end = start + pattern.Length;
                if (start < _nextAllowedStart)
                    return;
                if (_boundary == LiteralBoundary.Word)
                {
                    if (DetectsUnicodeFallback<TSearchMode>()
                        && ((start > 0 && input[start - 1] >= 0x80)
                            || (end < input.Length && input[end] >= 0x80)))
                    {
                        _unicodeFallbackStart = Math.Max(_nextAllowedStart, start);
                        return;
                    }

                    if ((start > 0 && FixedStringMatcher.IsWordByte(input[start - 1]))
                        || (end < input.Length && FixedStringMatcher.IsWordByte(input[end])))
                    {
                        return;
                    }
                }

                AddCandidate(start, matchedTerminalIndex);
            }

        }

        bool IsResolved(PendingCandidate pendingMatch)
        {
            if (_scanIndex >= _searchContent.Length - 1)
                return true;

            var unresolvedLength = pendingMatch.Start == _nextAllowedStart
                ? _terminalPatterns[pendingMatch.TerminalIndex].MaximumEarlierLength
                : _maximumPatternLength;
            return _scanIndex >= (long)pendingMatch.Start + unresolvedLength - 1;
        }

        bool TryGetEarliestCandidate(out PendingCandidate pendingMatch)
        {
            if (_pendingStorage.TryPeek(
                    out var start,
                    out var value))
            {
                pendingMatch = new PendingCandidate(start, value.TerminalIndex);
                return true;
            }

            pendingMatch = default;
            return false;
        }

        void RemoveCandidate(int start) => _pendingStorage.Remove(start);

        void DiscardCandidatesBefore(int start) => _pendingStorage.DiscardBefore(start);
    }

    private int GetNextNode(int nodeIndex, byte value)
    {
        while (nodeIndex != 0)
        {
            if (AhoCorasickAutomaton.TryGetTarget(
                    _nodes[nodeIndex],
                    _edges,
                    value,
                    out var target))
            {
                return target;
            }

            nodeIndex = _nodes[nodeIndex].Failure;
        }

        return _rootTargets[value];
    }

    public void Dispose()
    {
        _pendingStorage.Dispose();
    }

    private void AddCandidate(int start, int terminalIndex)
    {
        var end = start + _terminalPatterns[terminalIndex].Length;
        if (start < _nextAllowedStart
            || _boundary == LiteralBoundary.Record && (start != 0 || end != _searchContent.Length)
            || _boundary == LiteralBoundary.Line && !LiteralBoundaries.IsWholeLine(_searchContent.Span, start, end))
            return;

        _pendingStorage.AddOrUpdateMinimum(
            start,
            new PendingValue(terminalIndex));
    }

    private byte Normalize(byte value) => _ignoreCase ? AsciiByte.ToLowerAscii(value) : value;

    private readonly record struct PendingCandidate(int Start, int TerminalIndex);

    private readonly record struct PendingValue(int TerminalIndex) : IAhoCorasickPendingValue;

}
