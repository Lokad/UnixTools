using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using Lokad.UnixTools.Helpers;

namespace Lokad.UnixTools.Tools;

/// <summary>Builds the shared flattened representation used by byte and Unicode Aho-Corasick matchers.</summary>
internal sealed class AhoCorasickCompilation<TSymbol> : IDisposable
    where TSymbol : unmanaged, IEquatable<TSymbol>, IComparable<TSymbol>
{
    private const int CancellationPollingInterval = 4_096;
    private readonly int _indexedEdgeThreshold;
    private readonly CancellationToken _cancellationToken;
    private PooledArrayBuilder<NodeBuilder> _builders;
    private PooledArrayBuilder<BuilderEdge> _builderEdges;
    private PooledArrayBuilder<int> _queue;
    private PooledArrayBuilder<AhoCorasickTerminalPattern> _terminalPatterns;
    private BuilderTargetMap? _builderTargets;
    private bool _compiled;

    public AhoCorasickCompilation(
        AhoCorasickEdgeIndexing edgeIndexing,
        CancellationToken cancellationToken)
    {
        _indexedEdgeThreshold = edgeIndexing switch
        {
            AhoCorasickEdgeIndexing.Linear => int.MaxValue,
            AhoCorasickEdgeIndexing.IndexHighFanout => 8,
            _ => throw new ArgumentOutOfRangeException(
                nameof(edgeIndexing),
                edgeIndexing,
                "Unknown Aho-Corasick edge indexing mode.")
        };
        _cancellationToken = cancellationToken;
        _builders = default;
        _builderEdges = default;
        _queue = default;
        _terminalPatterns = default;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            _builders = new PooledArrayBuilder<NodeBuilder>(16);
            _builderEdges = new PooledArrayBuilder<BuilderEdge>(16);
            _queue = new PooledArrayBuilder<int>(16);
            _terminalPatterns = new PooledArrayBuilder<AhoCorasickTerminalPattern>(16);
            _builders.Add(new NodeBuilder(firstEdge: -1, outputLink: -1));
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public int GetOrAddTransition(int nodeIndex, TSymbol value)
    {
        ObjectDisposedException.ThrowIf(_compiled, this);
        if (TryGetTarget(nodeIndex, value, out var target))
            return target;

        target = _builders.Count;
        ref var builder = ref _builders[nodeIndex];
        _builderEdges.Add(new BuilderEdge(value, target, builder.FirstEdge));
        builder.FirstEdge = _builderEdges.Count - 1;
        builder.EdgeCount++;
        if (builder.EdgeCount == _indexedEdgeThreshold)
        {
            _builderTargets ??= new BuilderTargetMap(_cancellationToken);
            for (var edgeIndex = builder.FirstEdge;
                 edgeIndex >= 0;
                 edgeIndex = _builderEdges[edgeIndex].Next)
            {
                var edge = _builderEdges[edgeIndex];
                _builderTargets.Add(nodeIndex, edge.Value, edge.Target);
            }
        }
        else if (builder.EdgeCount > _indexedEdgeThreshold)
        {
            (_builderTargets
             ?? throw new InvalidOperationException("Indexed trie edges are unavailable."))
                .Add(nodeIndex, value, target);
        }

        _builders.Add(new NodeBuilder(firstEdge: -1, outputLink: -1));
        return target;
    }

    public bool TryAddTerminal(
        int nodeIndex,
        int alternativeIndex,
        int patternLength,
        int maximumEarlierPatternLength)
    {
        ObjectDisposedException.ThrowIf(_compiled, this);
        ref var builder = ref _builders[nodeIndex];
        if (builder.TerminalIndex >= 0)
            return false;

        builder.TerminalIndex = AddTerminal(
            alternativeIndex,
            patternLength,
            maximumEarlierPatternLength);
        return true;
    }

    public int AddStandaloneTerminal(
        int alternativeIndex,
        int patternLength,
        int maximumEarlierPatternLength)
    {
        ObjectDisposedException.ThrowIf(_compiled, this);
        return AddTerminal(alternativeIndex, patternLength, maximumEarlierPatternLength);
    }

    public AhoCorasickCompilationResult<TSymbol> Compile()
    {
        ObjectDisposedException.ThrowIf(_compiled, this);
        _cancellationToken.ThrowIfCancellationRequested();

        var edgesBeforeCancellationCheck = CancellationPollingInterval;
        for (var edgeIndex = _builders[0].FirstEdge;
             edgeIndex >= 0;
             edgeIndex = _builderEdges[edgeIndex].Next)
        {
            PollEdges();
            var childNodeIndex = _builderEdges[edgeIndex].Target;
            ref var child = ref _builders[childNodeIndex];
            child.Failure = 0;
            child.OutputLink = -1;
            _queue.Add(childNodeIndex);
        }

        var nodesBeforeCancellationCheck = 1_024;
        for (var queueIndex = 0; queueIndex < _queue.Count; queueIndex++)
        {
            PollNodes();
            var nodeIndex = _queue[queueIndex];
            for (var edgeIndex = _builders[nodeIndex].FirstEdge;
                 edgeIndex >= 0;
                 edgeIndex = _builderEdges[edgeIndex].Next)
            {
                PollEdges();
                var edge = _builderEdges[edgeIndex];
                var failure = _builders[nodeIndex].Failure;
                var failureTarget = 0;
                while (!TryGetTarget(failure, edge.Value, out failureTarget))
                {
                    PollEdges();
                    if (failure == 0)
                    {
                        failureTarget = 0;
                        break;
                    }

                    failure = _builders[failure].Failure;
                }

                ref var child = ref _builders[edge.Target];
                child.Failure = failureTarget == edge.Target ? 0 : failureTarget;
                child.OutputLink = _builders[child.Failure].TerminalIndex >= 0
                    ? child.Failure
                    : _builders[child.Failure].OutputLink;
                _queue.Add(edge.Target);
            }
        }

        _cancellationToken.ThrowIfCancellationRequested();
        var nodes = new AhoCorasickNode[_builders.Count];
        var edges = new AhoCorasickEdge<TSymbol>[_builderEdges.Count];
        var terminalPatterns = _terminalPatterns.WrittenSpan.ToArray();
        var nextEdgeOffset = 0;
        nodesBeforeCancellationCheck = 1_024;
        for (var nodeIndex = 0; nodeIndex < _builders.Count; nodeIndex++)
        {
            PollNodes();
            var builder = _builders[nodeIndex];
            var edgeStart = nextEdgeOffset;
            for (var edgeIndex = builder.FirstEdge;
                 edgeIndex >= 0;
                 edgeIndex = _builderEdges[edgeIndex].Next)
            {
                PollEdges();
                var edge = _builderEdges[edgeIndex];
                edges[nextEdgeOffset++] = new AhoCorasickEdge<TSymbol>(edge.Value, edge.Target);
            }
            if (nextEdgeOffset - edgeStart > 1)
            {
                Array.Sort(
                    edges,
                    edgeStart,
                    nextEdgeOffset - edgeStart,
                    EdgeValueComparer.Instance);
            }

            nodes[nodeIndex] = new AhoCorasickNode(
                edgeStart,
                nextEdgeOffset - edgeStart,
                builder.TerminalIndex,
                builder.Failure,
                builder.OutputLink);
        }

        _compiled = true;
        return new AhoCorasickCompilationResult<TSymbol>(nodes, edges, terminalPatterns);

        void PollEdges()
        {
            if (--edgesBeforeCancellationCheck > 0)
                return;

            _cancellationToken.ThrowIfCancellationRequested();
            edgesBeforeCancellationCheck = CancellationPollingInterval;
        }

        void PollNodes()
        {
            if (--nodesBeforeCancellationCheck > 0)
                return;

            _cancellationToken.ThrowIfCancellationRequested();
            nodesBeforeCancellationCheck = 1_024;
        }
    }

    public void Dispose()
    {
        _builderTargets?.Dispose();
        _builderTargets = null;
        _terminalPatterns.Dispose();
        _queue.Dispose();
        _builderEdges.Dispose();
        _builders.Dispose();
        _compiled = true;
    }

    private int AddTerminal(
        int alternativeIndex,
        int patternLength,
        int maximumEarlierPatternLength)
    {
        var terminalIndex = _terminalPatterns.Count;
        _terminalPatterns.Add(new AhoCorasickTerminalPattern(
            alternativeIndex,
            patternLength,
            maximumEarlierPatternLength));
        return terminalIndex;
    }

    private bool TryGetTarget(int nodeIndex, TSymbol value, out int target)
    {
        if (_builders[nodeIndex].EdgeCount >= _indexedEdgeThreshold)
        {
            return (_builderTargets
                    ?? throw new InvalidOperationException("Indexed trie edges are unavailable."))
                .TryGet(nodeIndex, value, out target);
        }

        for (var edgeIndex = _builders[nodeIndex].FirstEdge;
             edgeIndex >= 0;
             edgeIndex = _builderEdges[edgeIndex].Next)
        {
            var edge = _builderEdges[edgeIndex];
            if (!edge.Value.Equals(value))
                continue;

            target = edge.Target;
            return true;
        }

        target = 0;
        return false;
    }

    private struct NodeBuilder(int firstEdge, int outputLink)
    {
        public int FirstEdge = firstEdge;

        public int EdgeCount;

        public int TerminalIndex = -1;

        public int Failure;

        public int OutputLink = outputLink;
    }

    private readonly record struct BuilderEdge(TSymbol Value, int Target, int Next);

    private sealed class BuilderTargetMap : IDisposable
    {
        private const int InitialCapacity = 16;
        private readonly CancellationToken _cancellationToken;
        private BuilderTargetEntry[]? _entries;
        private int _capacity;
        private int _count;

        public BuilderTargetMap(CancellationToken cancellationToken)
        {
            _cancellationToken = cancellationToken;
        }

        public void Add(int nodeIndex, TSymbol value, int target)
        {
            EnsureCapacity();
            var entries = _entries
                          ?? throw new InvalidOperationException("Indexed trie edges are unavailable.");
            var slot = FindSlot(entries, _capacity, nodeIndex, value, out var found);
            if (found)
                throw new InvalidOperationException("A trie edge was indexed twice.");

            entries[slot] = new BuilderTargetEntry(nodeIndex + 1, value, target);
            _count++;

            void EnsureCapacity()
            {
                if (_entries != null && _count + 1 <= _capacity * 7 / 10)
                    return;

                var requestedCapacity = _entries == null
                    ? InitialCapacity
                    : checked(_capacity * 2);
                var resized = ArrayPool<BuilderTargetEntry>.Shared.Rent(requestedCapacity);
                resized.AsSpan(0, requestedCapacity).Clear();
                if (_entries is not { } previous)
                {
                    _entries = resized;
                    _capacity = requestedCapacity;
                    return;
                }

                try
                {
                    var entriesBeforeCancellationCheck = CancellationPollingInterval;
                    foreach (var entry in previous.AsSpan(0, _capacity))
                    {
                        if (--entriesBeforeCancellationCheck == 0)
                        {
                            _cancellationToken.ThrowIfCancellationRequested();
                            entriesBeforeCancellationCheck = CancellationPollingInterval;
                        }
                        if (entry.NodeIndexPlusOne == 0)
                            continue;

                        var resizedSlot = FindSlot(
                            resized,
                            requestedCapacity,
                            entry.NodeIndexPlusOne - 1,
                            entry.Value,
                            out var duplicated);
                        if (duplicated)
                            throw new InvalidOperationException("A trie edge was duplicated while resizing its index.");
                        resized[resizedSlot] = entry;
                    }
                }
                catch
                {
                    ArrayPool<BuilderTargetEntry>.Shared.Return(resized);
                    throw;
                }

                _entries = resized;
                _capacity = requestedCapacity;
                ArrayPool<BuilderTargetEntry>.Shared.Return(previous);
            }
        }

        public bool TryGet(int nodeIndex, TSymbol value, out int target)
        {
            if (_entries is not { } entries)
            {
                target = 0;
                return false;
            }

            var slot = FindSlot(entries, _capacity, nodeIndex, value, out var found);
            target = found ? entries[slot].Target : 0;
            return found;
        }

        public void Dispose()
        {
            if (_entries is not { } entries)
                return;

            _entries = null;
            ArrayPool<BuilderTargetEntry>.Shared.Return(entries);
            _capacity = 0;
            _count = 0;
        }

        private static int FindSlot(
            BuilderTargetEntry[] entries,
            int capacity,
            int nodeIndex,
            TSymbol value,
            out bool found)
        {
            var valueHash = unchecked((uint)EqualityComparer<TSymbol>.Default.GetHashCode(value));
            var hash = unchecked((uint)nodeIndex * 0x9E3779B1u ^ valueHash * 0x85EBCA77u);
            hash ^= hash >> 16;
            var slot = (int)(hash & (uint)(capacity - 1));
            while (true)
            {
                var entry = entries[slot];
                if (entry.NodeIndexPlusOne == 0)
                {
                    found = false;
                    return slot;
                }
                if (entry.NodeIndexPlusOne == nodeIndex + 1 && entry.Value.Equals(value))
                {
                    found = true;
                    return slot;
                }

                slot = (slot + 1) & (capacity - 1);
            }
        }
    }

    private readonly record struct BuilderTargetEntry(
        int NodeIndexPlusOne,
        TSymbol Value,
        int Target);

    private sealed class EdgeValueComparer : IComparer<AhoCorasickEdge<TSymbol>>
    {
        public static readonly EdgeValueComparer Instance = new();

        public int Compare(AhoCorasickEdge<TSymbol> left, AhoCorasickEdge<TSymbol> right) =>
            left.Value.CompareTo(right.Value);
    }
}

internal readonly record struct AhoCorasickCompilationResult<TSymbol>(
    AhoCorasickNode[] Nodes,
    AhoCorasickEdge<TSymbol>[] Edges,
    AhoCorasickTerminalPattern[] TerminalPatterns)
    where TSymbol : unmanaged, IEquatable<TSymbol>, IComparable<TSymbol>;

internal readonly record struct AhoCorasickEdge<TSymbol>(TSymbol Value, int Target)
    where TSymbol : unmanaged, IEquatable<TSymbol>, IComparable<TSymbol>;

internal readonly record struct AhoCorasickNode(
    int EdgeStart,
    int EdgeCount,
    int TerminalIndex,
    int Failure,
    int OutputLink);

internal readonly record struct AhoCorasickTerminalPattern(
    int AlternativeIndex,
    int Length,
    int MaximumEarlierLength);

internal enum AhoCorasickEdgeIndexing
{
    Linear,
    IndexHighFanout
}

internal static class AhoCorasickAutomaton
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool TryGetTarget<TSymbol>(
        AhoCorasickNode node,
        AhoCorasickEdge<TSymbol>[] edges,
        TSymbol edgeValue,
        out int edgeTarget)
        where TSymbol : unmanaged, IEquatable<TSymbol>, IComparable<TSymbol>
    {
        if (node.EdgeCount == 0)
        {
            edgeTarget = 0;
            return false;
        }
        if (node.EdgeCount == 1)
        {
            var edge = edges[node.EdgeStart];
            edgeTarget = edge.Target;
            return edge.Value.Equals(edgeValue);
        }

        var lower = node.EdgeStart;
        var upper = node.EdgeStart + node.EdgeCount - 1;
        while (lower <= upper)
        {
            var middle = lower + (upper - lower) / 2;
            var comparison = edges[middle].Value.CompareTo(edgeValue);
            if (comparison == 0)
            {
                edgeTarget = edges[middle].Target;
                return true;
            }

            if (comparison < 0)
                lower = middle + 1;
            else
                upper = middle - 1;
        }

        edgeTarget = 0;
        return false;
    }
}
