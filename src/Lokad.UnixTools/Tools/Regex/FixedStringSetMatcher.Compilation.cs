using System;
using System.Collections.Generic;
using System.Threading;

namespace Lokad.UnixTools.Tools;

internal sealed partial class FixedStringSetMatcher : IDisposable
{
    private const int CompilationCancellationPollingInterval = 4_096;

    // Value-type generic instantiations receive separate JIT bodies, so this test and the
    // guarded fallback work disappear from the byte-only automaton loops.
    private static bool DetectsUnicodeFallback<TSearchMode>()
        where TSearchMode : struct =>
        typeof(TSearchMode) == typeof(UnicodeFallbackSearchMode);

    public FixedStringSetMatcher(
        IReadOnlyList<ReadOnlyMemory<byte>> patterns,
        bool ignoreCase,
        bool detectUnicodeFallback,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _ignoreCase = ignoreCase;
        _detectUnicodeFallback = detectUnicodeFallback;
        var firstEmptyPatternIndex = -1;
        using var compilation = new AhoCorasickCompilation<byte>(
            AhoCorasickEdgeIndexing.Linear,
            cancellationToken);
        var patternsBeforeCancellationCheck = 1_024;
        for (var patternIndex = 0; patternIndex < patterns.Count; patternIndex++)
        {
            if (--patternsBeforeCancellationCheck == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                patternsBeforeCancellationCheck = 1_024;
            }

            var pattern = patterns[patternIndex];
            if (pattern.IsEmpty)
            {
                firstEmptyPatternIndex = patternIndex;
                break;
            }

            var maximumEarlierPatternLength = _maximumPatternLength;
            _maximumPatternLength = Math.Max(_maximumPatternLength, pattern.Length);
            var nodeIndex = 0;
            var bytesBeforeCancellationCheck = CompilationCancellationPollingInterval;
            foreach (var sourceValue in pattern.Span)
            {
                nodeIndex = compilation.GetOrAddTransition(nodeIndex, Normalize(sourceValue));
                if (--bytesBeforeCancellationCheck == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    bytesBeforeCancellationCheck = CompilationCancellationPollingInterval;
                }
            }

            compilation.TryAddTerminal(
                nodeIndex,
                patternIndex,
                pattern.Length,
                maximumEarlierPatternLength);
        }

        _emptyTerminalIndex = firstEmptyPatternIndex < 0
            ? -1
            : compilation.AddStandaloneTerminal(
                firstEmptyPatternIndex,
                patternLength: 0,
                _maximumPatternLength);
        var compiled = compilation.Compile();
        _nodes = compiled.Nodes;
        _edges = compiled.Edges;
        _terminalPatterns = compiled.TerminalPatterns;
        _rootTargets = new int[256];
        var root = _nodes[0];
        for (var edgeIndex = root.EdgeStart;
             edgeIndex < root.EdgeStart + root.EdgeCount;
             edgeIndex++)
        {
            _rootTargets[_edges[edgeIndex].Value] = _edges[edgeIndex].Target;
        }
    }
}
