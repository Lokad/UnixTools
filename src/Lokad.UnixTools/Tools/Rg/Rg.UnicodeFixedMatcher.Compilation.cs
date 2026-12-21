using System;
using System.Collections.Generic;
using System.Threading;

namespace Lokad.UnixTools.Tools.Rg;

public sealed partial class Rg
{
    private sealed partial class UnicodeFixedMatcher
    {
        public UnicodeFixedMatcher(
            IReadOnlyList<ReadOnlyMemory<byte>> patterns,
            bool ignoreCase,
            bool wordMatch,
            CancellationToken cancellationToken)
        {
            _ignoreCase = ignoreCase;
            _wordMatch = wordMatch;
            cancellationToken.ThrowIfCancellationRequested();
            using var compilation = new AhoCorasickCompilation<int>(
                AhoCorasickEdgeIndexing.IndexHighFanout,
                cancellationToken);
            var firstEmptyPatternIndex = -1;
            var patternsBeforeCancellationCheck = 1_024;
            for (var patternIndex = 0; patternIndex < patterns.Count; patternIndex++)
            {
                if (--patternsBeforeCancellationCheck == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    patternsBeforeCancellationCheck = 1_024;
                }
                var pattern = patterns[patternIndex].Span;
                if (pattern.IsEmpty)
                {
                    if (firstEmptyPatternIndex < 0)
                        firstEmptyPatternIndex = patternIndex;
                    // Retain alternatives: word assertions can reject an earlier empty match.
                    continue;
                }

                var maximumEarlierPatternRuneLength = _maximumPatternRuneLength;
                var nodeIndex = 0;
                var patternRuneLength = 0;
                var bytesBeforeCancellationCheck = CancellationPollingInterval;
                for (var byteOffset = 0; byteOffset < pattern.Length;)
                {
                    var value = DecodeUnit(pattern[byteOffset..], out var bytesConsumed);
                    nodeIndex = compilation.GetOrAddTransition(nodeIndex, value);
                    patternRuneLength++;
                    byteOffset += bytesConsumed;
                    bytesBeforeCancellationCheck -= bytesConsumed;
                    if (bytesBeforeCancellationCheck <= 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        bytesBeforeCancellationCheck = CancellationPollingInterval;
                    }
                }

                _maximumPatternRuneLength = Math.Max(_maximumPatternRuneLength, patternRuneLength);
                compilation.TryAddTerminal(nodeIndex, patternIndex, patternRuneLength, maximumEarlierPatternRuneLength);
            }

            _emptyTerminalIndex = firstEmptyPatternIndex < 0
                ? -1
                : compilation.AddStandaloneTerminal(firstEmptyPatternIndex, patternLength: 0, _maximumPatternRuneLength);
            var compiled = compilation.Compile();
            _nodes = compiled.Nodes;
            _edges = compiled.Edges;
            _terminalPatterns = compiled.TerminalPatterns;
        }
    }
}
