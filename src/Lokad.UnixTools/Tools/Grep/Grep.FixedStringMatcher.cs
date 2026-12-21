// Implements grep's byte-oriented fixed-string search path. A shared Aho-Corasick
// plan scans every pattern at once, while the only-matching cursor adds bounded,
// pooled lookahead to preserve GNU leftmost-longest, non-overlapping output without
// rescanning the subject or retaining one candidate object per byte.

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

public sealed partial class Grep
{
    /// <summary>
    /// Compiles byte-oriented fixed patterns for grep matching.
    /// </summary>
    /// <remarks>
    /// Searches use one Aho-Corasick automaton for all patterns. Only-matching lines add a linear
    /// preflight when a deep suffix chain or oversized lookahead would otherwise dominate work.
    /// </remarks>
    private sealed class FixedStringSearchPlan
    {
        public static FixedStringSearchPlan Empty { get; } = new(
            Array.Empty<ReadOnlyMemory<byte>>(),
            ignoreCase: false,
            buildOnlyMatchIndex: false);

        internal readonly IReadOnlyList<ReadOnlyMemory<byte>> _patterns;
        internal readonly SetNode[] _setNodes;
        private readonly SetEdge[] _setEdges;
        internal readonly int[] _terminalPatternIndices;
        private readonly int[][] _terminalAncestors;
        private readonly int[] _terminalNodeIndices;
        private readonly bool _ignoreCase;
        private readonly bool _hasEmptyPattern;
        private readonly int _maximumPatternLength;
        private readonly int _minimumPatternLength = int.MaxValue;
        private readonly int _maximumOutputChainLength;

        public FixedStringSearchPlan(
            IReadOnlyList<ReadOnlyMemory<byte>> patterns,
            bool ignoreCase,
            bool buildOnlyMatchIndex)
        {
            _patterns = patterns;
            _ignoreCase = ignoreCase;
            var nodeBuilders = new List<SetNodeBuilder> { new(firstEdge: -1, firstPattern: -1) };
            var edgeBuilders = new List<SetEdgeBuilder>();
            var patternBuilders = new List<SetPatternBuilder>();
            var transitions = new Dictionary<SetTransition, int>();
            for (var patternIndex = 0; patternIndex < patterns.Count; patternIndex++)
            {
                var pattern = patterns[patternIndex].Span;
                if (pattern.IsEmpty)
                {
                    _hasEmptyPattern = true;
                    continue;
                }

                _maximumPatternLength = Math.Max(_maximumPatternLength, pattern.Length);
                _minimumPatternLength = Math.Min(_minimumPatternLength, pattern.Length);

                var nodeIndex = 0;
                foreach (var sourceValue in pattern)
                {
                    var value = Normalize(sourceValue);
                    var transition = new SetTransition(nodeIndex, value);
                    if (!transitions.TryGetValue(transition, out var nextNodeIndex))
                    {
                        nextNodeIndex = nodeBuilders.Count;
                        transitions.Add(transition, nextNodeIndex);
                        var node = nodeBuilders[nodeIndex];
                        edgeBuilders.Add(new SetEdgeBuilder(value, nextNodeIndex, node.FirstEdge));
                        node.FirstEdge = edgeBuilders.Count - 1;
                        nodeBuilders[nodeIndex] = node;
                        nodeBuilders.Add(new SetNodeBuilder(firstEdge: -1, firstPattern: -1));
                    }

                    nodeIndex = nextNodeIndex;
                }

                var terminal = nodeBuilders[nodeIndex];
                patternBuilders.Add(new SetPatternBuilder(patternIndex, terminal.FirstPattern));
                terminal.FirstPattern = patternBuilders.Count - 1;
                terminal.PatternCount++;
                nodeBuilders[nodeIndex] = terminal;
            }

            var queue = new Queue<int>();
            for (var edgeIndex = nodeBuilders[0].FirstEdge;
                 edgeIndex >= 0;
                 edgeIndex = edgeBuilders[edgeIndex].Next)
            {
                var childNodeIndex = edgeBuilders[edgeIndex].Target;
                var child = nodeBuilders[childNodeIndex];
                child.Failure = 0;
                child.OutputLink = -1;
                child.OutputChainLength = child.PatternCount > 0 ? 1 : 0;
                _maximumOutputChainLength = Math.Max(
                    _maximumOutputChainLength,
                    child.OutputChainLength);
                nodeBuilders[childNodeIndex] = child;
                queue.Enqueue(childNodeIndex);
            }

            while (queue.Count > 0)
            {
                var nodeIndex = queue.Dequeue();
                for (var edgeIndex = nodeBuilders[nodeIndex].FirstEdge;
                     edgeIndex >= 0;
                     edgeIndex = edgeBuilders[edgeIndex].Next)
                {
                    var edge = edgeBuilders[edgeIndex];
                    var failure = nodeBuilders[nodeIndex].Failure;
                    while (failure != 0
                           && !transitions.TryGetValue(
                               new SetTransition(failure, edge.Value),
                               out _))
                    {
                        failure = nodeBuilders[failure].Failure;
                    }

                    if (!transitions.TryGetValue(
                            new SetTransition(failure, edge.Value),
                            out var failureTarget))
                    {
                        failureTarget = 0;
                    }

                    var child = nodeBuilders[edge.Target];
                    child.Failure = failureTarget == edge.Target ? 0 : failureTarget;
                    child.OutputLink = nodeBuilders[child.Failure].PatternCount > 0
                        ? child.Failure
                        : nodeBuilders[child.Failure].OutputLink;
                    child.OutputChainLength = (child.PatternCount > 0 ? 1 : 0)
                        + nodeBuilders[child.Failure].OutputChainLength;
                    _maximumOutputChainLength = Math.Max(
                        _maximumOutputChainLength,
                        child.OutputChainLength);
                    nodeBuilders[edge.Target] = child;
                    queue.Enqueue(edge.Target);
                }
            }

            _setNodes = new SetNode[nodeBuilders.Count];
            _setEdges = new SetEdge[edgeBuilders.Count];
            _terminalPatternIndices = new int[patterns.Count - (_hasEmptyPattern ? 1 : 0)];
            var nextEdgeOffset = 0;
            var nextPatternOffset = 0;
            var terminalNodeCount = 0;
            for (var nodeIndex = 0; nodeIndex < nodeBuilders.Count; nodeIndex++)
            {
                var builder = nodeBuilders[nodeIndex];
                var edgeStart = nextEdgeOffset;
                for (var edgeIndex = builder.FirstEdge;
                     edgeIndex >= 0;
                     edgeIndex = edgeBuilders[edgeIndex].Next)
                {
                    var edge = edgeBuilders[edgeIndex];
                    _setEdges[nextEdgeOffset++] = new SetEdge(edge.Value, edge.Target);
                }
                SortEdges(edgeStart, nextEdgeOffset);

                var patternStart = nextPatternOffset;
                for (var patternOffset = builder.FirstPattern;
                     patternOffset >= 0;
                     patternOffset = patternBuilders[patternOffset].Next)
                {
                    _terminalPatternIndices[nextPatternOffset++] =
                        patternBuilders[patternOffset].PatternIndex;
                }

                _setNodes[nodeIndex] = new SetNode(
                    edgeStart,
                    nextEdgeOffset - edgeStart,
                    patternStart,
                    nextPatternOffset - patternStart,
                    builder.Failure,
                    builder.OutputLink,
                    builder.PatternCount > 0 ? terminalNodeCount++ : -1);
            }

            if (!buildOnlyMatchIndex || _maximumOutputChainLength <= 1)
            {
                _terminalNodeIndices = Array.Empty<int>();
                _terminalAncestors = Array.Empty<int[]>();
                return;
            }

            _terminalNodeIndices = new int[terminalNodeCount];
            var directTerminalAncestors = new int[terminalNodeCount];
            Array.Fill(directTerminalAncestors, -1);
            for (var nodeIndex = 0; nodeIndex < _setNodes.Length; nodeIndex++)
            {
                var node = _setNodes[nodeIndex];
                if (node.TerminalOrdinal < 0)
                {
                    continue;
                }

                _terminalNodeIndices[node.TerminalOrdinal] = nodeIndex;
                if (node.OutputLink >= 0)
                {
                    directTerminalAncestors[node.TerminalOrdinal] =
                        _setNodes[node.OutputLink].TerminalOrdinal;
                }
            }

            var ancestorLevelCount = 1;
            while ((1L << ancestorLevelCount) <= _maximumOutputChainLength)
            {
                ancestorLevelCount++;
            }

            _terminalAncestors = new int[ancestorLevelCount][];
            _terminalAncestors[0] = directTerminalAncestors;
            for (var level = 1; level < ancestorLevelCount; level++)
            {
                var ancestors = new int[terminalNodeCount];
                var previousAncestors = _terminalAncestors[level - 1];
                for (var ordinal = 0; ordinal < ancestors.Length; ordinal++)
                {
                    var previousAncestor = previousAncestors[ordinal];
                    ancestors[ordinal] = previousAncestor < 0
                        ? -1
                        : previousAncestors[previousAncestor];
                }

                _terminalAncestors[level] = ancestors;
            }

            byte Normalize(byte value) =>
                ignoreCase ? AsciiByte.ToLowerAscii(value) : value;

            void SortEdges(int start, int end)
            {
                for (var index = start + 1; index < end; index++)
                {
                    var edge = _setEdges[index];
                    var insertionIndex = index;
                    while (insertionIndex > start
                           && _setEdges[insertionIndex - 1].Value > edge.Value)
                    {
                        _setEdges[insertionIndex] = _setEdges[insertionIndex - 1];
                        insertionIndex--;
                    }

                    _setEdges[insertionIndex] = edge;
                }
            }
        }

        public int MaximumPatternLength => _maximumPatternLength;

        public int MinimumPatternLength => _minimumPatternLength == int.MaxValue
            ? 0
            : _minimumPatternLength;

        public int PatternCount => _patterns.Count;

        public int MaximumOutputChainLength => _maximumOutputChainLength;

        public bool Contains(ReadOnlySpan<byte> line, bool wordMatch)
        {
            if (HasMatchingEmptyPattern(line, wordMatch))
            {
                return true;
            }

            var nodeIndex = 0;
            for (var lineIndex = 0; lineIndex < line.Length; lineIndex++)
            {
                nodeIndex = Advance(nodeIndex, line[lineIndex]);
                var matchEnd = lineIndex + 1;
                if (wordMatch && matchEnd < line.Length && IsWordByte(line[matchEnd]))
                {
                    continue;
                }

                if (MatchesAtNode(nodeIndex, matchEnd, line))
                {
                    return true;
                }

                for (var outputLink = _setNodes[nodeIndex].OutputLink;
                     outputLink >= 0;
                     outputLink = _setNodes[outputLink].OutputLink)
                {
                    if (MatchesAtNode(outputLink, matchEnd, line))
                    {
                        return true;
                    }
                }
            }

            return false;

            bool MatchesAtNode(
                int terminalNodeIndex,
                int matchEnd,
                ReadOnlySpan<byte> candidateLine)
            {
                var node = _setNodes[terminalNodeIndex];
                if (node.PatternCount == 0)
                {
                    return false;
                }

                if (!wordMatch)
                {
                    return true;
                }

                for (var offset = node.PatternStart;
                     offset < node.PatternStart + node.PatternCount;
                     offset++)
                {
                    var patternLength = _patterns[_terminalPatternIndices[offset]].Length;
                    var matchStart = matchEnd - patternLength;
                    var leftBoundary = matchStart == 0 || !IsWordByte(candidateLine[matchStart - 1]);
                    if (leftBoundary)
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        public bool HasMatchingEmptyPattern(ReadOnlySpan<byte> line, bool wordMatch)
        {
            if (!_hasEmptyPattern)
            {
                return false;
            }

            if (!wordMatch || line.IsEmpty || !IsWordByte(line[0]) || !IsWordByte(line[^1]))
            {
                return true;
            }

            for (var index = 1; index < line.Length; index++)
            {
                if (!IsWordByte(line[index - 1]) && !IsWordByte(line[index]))
                {
                    return true;
                }
            }

            return false;
        }

        public bool MatchesWholeLine(ReadOnlySpan<byte> line)
        {
            if (line.IsEmpty)
            {
                return _hasEmptyPattern;
            }

            var nodeIndex = 0;
            foreach (var value in line)
            {
                nodeIndex = Advance(nodeIndex, value);
            }

            while (nodeIndex >= 0)
            {
                var node = _setNodes[nodeIndex];
                for (var offset = node.PatternStart;
                     offset < node.PatternStart + node.PatternCount;
                     offset++)
                {
                    if (_patterns[_terminalPatternIndices[offset]].Length == line.Length)
                    {
                        return true;
                    }
                }

                nodeIndex = node.OutputLink;
            }

            return false;
        }

        internal int Advance(int nodeIndex, byte sourceValue)
        {
            var value = _ignoreCase ? AsciiByte.ToLowerAscii(sourceValue) : sourceValue;
            int target;
            while (!TryGetTarget(nodeIndex, value, out target))
            {
                if (nodeIndex == 0)
                {
                    return 0;
                }

                nodeIndex = _setNodes[nodeIndex].Failure;
            }

            return target;

            bool TryGetTarget(int candidateNodeIndex, byte candidateValue, out int candidateTarget)
            {
                var node = _setNodes[candidateNodeIndex];
                var low = node.EdgeStart;
                var high = node.EdgeStart + node.EdgeCount - 1;
                while (low <= high)
                {
                    var middle = low + (high - low) / 2;
                    var edge = _setEdges[middle];
                    if (edge.Value == candidateValue)
                    {
                        candidateTarget = edge.Target;
                        return true;
                    }

                    if (edge.Value < candidateValue)
                    {
                        low = middle + 1;
                    }
                    else
                    {
                        high = middle - 1;
                    }
                }

                candidateTarget = 0;
                return false;
            }
        }

        internal static bool IsWordByte(byte value) =>
            value is >= (byte)'0' and <= (byte)'9'
                or >= (byte)'A' and <= (byte)'Z'
                or >= (byte)'a' and <= (byte)'z'
                or (byte)'_';

        internal int GetPatternLength(SetNode node) =>
            _patterns[_terminalPatternIndices[node.PatternStart]].Length;

        internal int FindLongestTerminalNode(int nodeIndex, int maximumPatternLength)
        {
            if (maximumPatternLength <= 0)
            {
                return -1;
            }

            var terminalNodeIndex = _setNodes[nodeIndex].PatternCount > 0
                ? nodeIndex
                : _setNodes[nodeIndex].OutputLink;
            if (terminalNodeIndex < 0
                || GetPatternLength(_setNodes[terminalNodeIndex]) <= maximumPatternLength)
            {
                return terminalNodeIndex;
            }

            if (_terminalAncestors.Length == 0)
            {
                return -1;
            }

            var terminalOrdinal = _setNodes[terminalNodeIndex].TerminalOrdinal;
            for (var level = _terminalAncestors.Length - 1; level >= 0; level--)
            {
                var ancestorOrdinal = _terminalAncestors[level][terminalOrdinal];
                if (ancestorOrdinal >= 0
                    && GetPatternLength(_setNodes[_terminalNodeIndices[ancestorOrdinal]])
                    > maximumPatternLength)
                {
                    terminalOrdinal = ancestorOrdinal;
                }
            }

            var matchingOrdinal = _terminalAncestors[0][terminalOrdinal];
            return matchingOrdinal < 0 ? -1 : _terminalNodeIndices[matchingOrdinal];
        }

        private readonly record struct SetTransition(int NodeIndex, byte Value);

        private struct SetNodeBuilder(int firstEdge, int firstPattern)
        {
            public int FirstEdge = firstEdge;
            public int FirstPattern = firstPattern;
            public int PatternCount;
            public int Failure;
            public int OutputLink = -1;
            public int OutputChainLength;
        }

        private readonly record struct SetEdgeBuilder(byte Value, int Target, int Next);

        private readonly record struct SetPatternBuilder(int PatternIndex, int Next);

        internal readonly record struct SetNode(
            int EdgeStart,
            int EdgeCount,
            int PatternStart,
            int PatternCount,
            int Failure,
            int OutputLink,
            int TerminalOrdinal);

        private readonly record struct SetEdge(byte Value, int Target);
    }

    /// <summary>Enumerates leftmost non-overlapping fixed-string matches without retaining output.</summary>
    private struct FixedStringOnlyMatchCursor : IDisposable
    {
        private const int MaximumOutputChainWithoutPreflight = 64;
        private const int MaximumPackedLookaheadBytesWithoutPreflight = 1024 * 1024;

        private readonly ReadOnlyMemory<byte> _line;
        private readonly FixedStringSearchPlan _searchPlan;
        private readonly bool _wordMatch;
        private readonly int _maximumMatchingPatternLength;
        private readonly int _minimumPatternLength;
        private readonly int _candidateBufferCapacity;
        private readonly int _candidateCodeBits;
        private readonly ulong _candidateCodeMask;
        private readonly int _candidateWordCount;
        // Pattern-index codes keep lookahead proportional to information content instead of
        // reserving one four-byte length for every possible start in a very long line.
        private ulong[] _candidateCodes;
        private int _nodeIndex;
        private int _scanIndex;
        private int _minimumStart;
        private int _candidateStart;
        private int _pendingStart;
        private int _pendingLength;
        private bool _disposed;

        public FixedStringOnlyMatchCursor(
            ReadOnlyMemory<byte> line,
            FixedStringSearchPlan searchPlan,
            bool wordMatch)
        {
            _line = line;
            _searchPlan = searchPlan;
            _wordMatch = wordMatch;
            _candidateCodeBits = GetCandidateCodeBits(searchPlan.PatternCount);
            _candidateCodeMask = (1UL << _candidateCodeBits) - 1;
            var maximumMatchingPatternLength = searchPlan.MaximumPatternLength;
            var packedLookaheadBytes = (
                (long)Math.Min(line.Length, maximumMatchingPatternLength) * _candidateCodeBits
                + 7) / 8;
            if (searchPlan.MaximumOutputChainLength > MaximumOutputChainWithoutPreflight
                || packedLookaheadBytes > MaximumPackedLookaheadBytesWithoutPreflight)
            {
                maximumMatchingPatternLength = FindMaximumMatchingPatternLength();
            }

            _maximumMatchingPatternLength = maximumMatchingPatternLength;
            _minimumPatternLength = searchPlan.MinimumPatternLength;
            var lookaheadStartCount = maximumMatchingPatternLength == 0
                ? 0
                : maximumMatchingPatternLength - _minimumPatternLength + 1;
            _candidateBufferCapacity = Math.Min(line.Length, lookaheadStartCount);
            _candidateWordCount = _candidateBufferCapacity == 0
                ? 0
                : checked((int)(((long)_candidateBufferCapacity * _candidateCodeBits + 63) / 64));
            _candidateCodes = Array.Empty<ulong>();
            _nodeIndex = 0;
            _scanIndex = 0;
            _minimumStart = 0;
            _candidateStart = -1;
            _pendingStart = -1;
            _pendingLength = 0;
            _disposed = false;
            IsMatch = false;

            var hasNonEmptyMatch = maximumMatchingPatternLength > 0
                && TryFindNextCandidate(out _pendingStart, out _pendingLength);
            IsMatch = hasNonEmptyMatch || searchPlan.HasMatchingEmptyPattern(line.Span, wordMatch);

            static int GetCandidateCodeBits(int patternCount)
            {
                var bits = 1;
                while ((1L << bits) <= patternCount)
                {
                    bits++;
                }

                return bits;
            }

            int FindMaximumMatchingPatternLength()
            {
                var maximumLength = 0;
                var nodeIndex = 0;
                var candidateLine = line.Span;
                for (var lineIndex = 0; lineIndex < candidateLine.Length; lineIndex++)
                {
                    nodeIndex = searchPlan.Advance(nodeIndex, candidateLine[lineIndex]);
                    var matchEnd = lineIndex + 1;
                    if (wordMatch
                        && matchEnd < candidateLine.Length
                        && FixedStringSearchPlan.IsWordByte(candidateLine[matchEnd]))
                    {
                        continue;
                    }

                    for (var terminalNodeIndex = searchPlan._setNodes[nodeIndex].PatternCount > 0
                             ? nodeIndex
                             : searchPlan._setNodes[nodeIndex].OutputLink;
                         terminalNodeIndex >= 0;
                         terminalNodeIndex = searchPlan._setNodes[terminalNodeIndex].OutputLink)
                    {
                        var node = searchPlan._setNodes[terminalNodeIndex];
                        var patternLength = searchPlan.GetPatternLength(node);
                        if (patternLength <= maximumLength)
                        {
                            break;
                        }

                        var matchStart = matchEnd - patternLength;
                        if (wordMatch
                            && matchStart > 0
                            && FixedStringSearchPlan.IsWordByte(candidateLine[matchStart - 1]))
                        {
                            continue;
                        }

                        maximumLength = patternLength;
                        break;
                    }

                    if (maximumLength == searchPlan.MaximumPatternLength)
                    {
                        break;
                    }
                }

                return maximumLength;
            }
        }

        public bool IsMatch { get; }

        public bool TryGetNext(out ReadOnlyMemory<byte> match)
        {
            if (_pendingStart < 0
                && !TryFindNextCandidate(out _pendingStart, out _pendingLength))
            {
                match = ReadOnlyMemory<byte>.Empty;
                return false;
            }

            match = _line[_pendingStart..(_pendingStart + _pendingLength)];
            _pendingStart = -1;
            _pendingLength = 0;
            return true;
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;
            if (_candidateCodes.Length > 0)
            {
                ArrayPool<ulong>.Shared.Return(_candidateCodes);
                _candidateCodes = Array.Empty<ulong>();
            }
        }

        private bool TryFindNextCandidate(out int selectedStart, out int selectedLength)
        {
            if (_candidateBufferCapacity == 0)
            {
                selectedStart = -1;
                selectedLength = 0;
                return false;
            }

            var line = _line.Span;
            while (true)
            {
                if (_candidateStart >= 0
                    && (_scanIndex == line.Length
                        || (long)_scanIndex
                        >= (long)_candidateStart + _maximumMatchingPatternLength))
                {
                    selectedStart = _candidateStart;
                    var selectedCode = GetCandidateCode(selectedStart);
                    selectedLength = selectedCode == 0
                        ? 0
                        : _searchPlan._patterns[selectedCode - 1].Length;
                    var nextMinimumStart = selectedStart + selectedLength;
                    var clearStart = Math.Max(
                        _minimumStart,
                        _scanIndex - _maximumMatchingPatternLength);
                    var clearEnd = Math.Min(
                        nextMinimumStart,
                        _scanIndex - _minimumPatternLength + 1);
                    for (var start = clearStart; start < clearEnd; start++)
                    {
                        SetCandidateCode(start, 0);
                    }

                    _minimumStart = nextMinimumStart;
                    _candidateStart = -1;
                    var latestCandidateStart = _scanIndex - _minimumPatternLength;
                    for (var start = _minimumStart; start <= latestCandidateStart; start++)
                    {
                        if (GetCandidateCode(start) > 0)
                        {
                            _candidateStart = start;
                            break;
                        }
                    }

                    return true;
                }

                if (_scanIndex == line.Length)
                {
                    selectedStart = -1;
                    selectedLength = 0;
                    return false;
                }

                _nodeIndex = _searchPlan.Advance(_nodeIndex, line[_scanIndex]);
                _scanIndex++;
                if (_wordMatch
                    && _scanIndex < line.Length
                    && FixedStringSearchPlan.IsWordByte(line[_scanIndex]))
                {
                    continue;
                }

                if (_candidateStart >= 0)
                {
                    var candidateExtensionLength = _scanIndex - _candidateStart;
                    var candidateTerminalNodeIndex = _searchPlan.FindLongestTerminalNode(
                        _nodeIndex,
                        candidateExtensionLength);
                    if (candidateTerminalNodeIndex >= 0)
                    {
                        var candidateNode = _searchPlan._setNodes[candidateTerminalNodeIndex];
                        if (_searchPlan.GetPatternLength(candidateNode) == candidateExtensionLength)
                        {
                            var candidatePatternIndex =
                                _searchPlan._terminalPatternIndices[candidateNode.PatternStart];
                            SetCandidateCode(_candidateStart, candidatePatternIndex + 1);
                            continue;
                        }
                    }
                }

                var maximumEligiblePatternLength = _scanIndex - _minimumStart;
                for (var terminalNodeIndex = _searchPlan.FindLongestTerminalNode(
                         _nodeIndex,
                         maximumEligiblePatternLength);
                     terminalNodeIndex >= 0;
                     terminalNodeIndex = _searchPlan._setNodes[terminalNodeIndex].OutputLink)
                {
                    var node = _searchPlan._setNodes[terminalNodeIndex];
                    if (node.PatternCount == 0)
                    {
                        continue;
                    }

                    var patternIndex = _searchPlan._terminalPatternIndices[node.PatternStart];
                    var patternLength = _searchPlan._patterns[patternIndex].Length;
                    var matchStart = _scanIndex - patternLength;
                    if (matchStart < _minimumStart
                        || _wordMatch
                        && matchStart > 0
                        && FixedStringSearchPlan.IsWordByte(line[matchStart - 1]))
                    {
                        continue;
                    }

                    var candidateCode = patternIndex + 1;
                    var existingCode = GetCandidateCode(matchStart);
                    if (existingCode == 0
                        || _searchPlan._patterns[existingCode - 1].Length < patternLength)
                    {
                        SetCandidateCode(matchStart, candidateCode);
                    }

                    if (_candidateStart < 0 || matchStart < _candidateStart)
                    {
                        _candidateStart = matchStart;
                    }

                    // Once a maximum-length match ends, every suffix output starts later and
                    // must overlap it. Earlier candidates have already matured before this byte.
                    if (patternLength == _maximumMatchingPatternLength)
                    {
                        break;
                    }
                }
            }
        }

        private int GetCandidateCode(int start)
        {
            if (_candidateCodes.Length == 0)
            {
                return 0;
            }

            var slot = start % _candidateBufferCapacity;
            var bitIndex = (long)slot * _candidateCodeBits;
            var wordIndex = (int)(bitIndex / 64);
            var shift = (int)(bitIndex % 64);
            var value = _candidateCodes[wordIndex] >> shift;
            if (shift + _candidateCodeBits > 64)
            {
                value |= _candidateCodes[wordIndex + 1] << (64 - shift);
            }

            return (int)(value & _candidateCodeMask);
        }

        private void SetCandidateCode(int start, int candidateCode)
        {
            if (_candidateCodes.Length == 0)
            {
                if (candidateCode == 0)
                {
                    return;
                }

                _candidateCodes = ArrayPool<ulong>.Shared.Rent(_candidateWordCount);
                Array.Clear(_candidateCodes, 0, _candidateWordCount);
            }

            var slot = start % _candidateBufferCapacity;
            var bitIndex = (long)slot * _candidateCodeBits;
            var wordIndex = (int)(bitIndex / 64);
            var shift = (int)(bitIndex % 64);
            var firstBitCount = Math.Min(_candidateCodeBits, 64 - shift);
            var firstMask = ((1UL << firstBitCount) - 1) << shift;
            var value = (ulong)candidateCode;
            _candidateCodes[wordIndex] = (_candidateCodes[wordIndex] & ~firstMask)
                | (value << shift & firstMask);

            var remainingBitCount = _candidateCodeBits - firstBitCount;
            if (remainingBitCount > 0)
            {
                var remainingMask = (1UL << remainingBitCount) - 1;
                _candidateCodes[wordIndex + 1] = (_candidateCodes[wordIndex + 1] & ~remainingMask)
                    | (value >> firstBitCount & remainingMask);
            }
        }
    }
}
