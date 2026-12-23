using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools.Rg;

public sealed partial class Rg
{
    // One owner processes lines sequentially. Only before-context survives a call;
    // copying it prevents a short context line from pinning an entire read batch.
    private sealed class LineSearch(
        Rg owner, IShellHost host, InputName path,
        PatternSet patterns, SearchBudget budget, SearchOutput groups, bool knownBinary, EncodingLineReader input) : IDisposable
    {
        private readonly record struct BufferedLine(int Number, long Offset, byte[] Content, MatchCounts? Counts)
        {
            public LineInfo Line => new(Number, Content, LineKind.Context, Offset, null) { Counts = Counts };
        }

        private readonly Queue<BufferedLine> _before = new();
        private readonly bool _onlyMatching = owner._args.OnlyMatching && !owner._args.InvertMatch && !owner._args.JsonOutput;
        private readonly int _beforeLimit = knownBinary ? 0 : owner._beforeContext;
        private int _after;
        private int _lineNumber;
        private int _matches;
        private StopState _stop;
        private bool _separateBinaryGroup;
        private long _bytes;
        private bool Binary => knownBinary || input.IsBinaryAt(_bytes) && !owner._args.JsonOutput;
        private long _retainedMemory;
        private long _queueMemory;

        public bool HasMatch => _matches > 0;
        public bool Completed { get; private set; }
        public DescriptorWriteResult Output { get; private set; } = DescriptorWriteResult.Open;

        public async ValueTask ProcessAsync(ReadOnlyMemory<byte> line, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Completed)
                return;
            if (line.Length >= ByteMemoryBuilder.MaxMemoryBuilderBytes)
                throw new ByteMemoryBuilder.LimitExceededException();
            var offset = _bytes;
            _bytes += line.Length;
            _lineNumber++;

            var lineMemory = SearchBudget.GetLineMemoryBytes(1, line.Length);
            budget.Charge(lineMemory);
            try
            {
                var trailing = owner._maxMatches > 0 && _matches >= owner._maxMatches;
                var contextOnly = trailing && owner._args.Passthru;
                var highlight = owner.Color && (!owner._args.InvertMatch || owner.HasContext || owner._args.Passthru);
                var needSpans = highlight || _onlyMatching || owner.PrintEachMatch || (owner._args.Column || owner._args.JsonOutput || groups.Stats != null || owner._replacement != null) && !owner._args.InvertMatch;
                var spans = needSpans && !Binary && !contextOnly
                    ? patterns.EnumerateLineMatches(line, cancellationToken) : null;
                if (spans != null && !owner._args.InvertMatch && groups.Stats is { } stats)
                    spans = stats.Count(spans, line.Length);
                using var occurrences = spans?.GetEnumerator();
                // After reaching -m, classify the remaining context normally
                // but never extend that window when another line matches.
                var positioned = occurrences?.MoveNext() == true ? occurrences : null;
                var matched = !contextOnly && (occurrences == null ? owner.IsLineMatch(line, patterns, cancellationToken)
                    : owner._args.InvertMatch == (positioned == null));
                var stop = owner.ShouldStop(ref _stop, matched, input, _bytes);
                if (matched)
                {
                    // Binary detection stops the printer on its first output
                    // event. Pending before-context precedes the match itself.
                    if (Binary && _beforeLimit > 0 && _lineNumber > 1)
                    {
                        _separateBinaryGroup = groups.HasGapBefore(_lineNumber - _beforeLimit);
                        Completed = true;
                        return;
                    }
                    if (!trailing)
                        _matches++;
                    if (Binary)
                    {
                        Completed = true;
                        return;
                    }
                    groups.Stats?.Add(1, 0);
                    while (Output.CanAcceptMore && _before.TryDequeue(out var before))
                    {
                        await WriteAsync(before.Line, null).ConfigureAwait(false);
                        Release(before);
                    }
                    if (Output.CanAcceptMore && _onlyMatching && occurrences != null && owner._replacement == null)
                    {
                        do
                        {
                            var span = occurrences.Current;
                            var value = span.Start == line.Length
                                ? new LineInfo(_lineNumber, line, LineKind.OnlyMatching, offset, null)
                                : new LineInfo(_lineNumber, line.Slice(span.Start, span.Length),
                                    LineKind.OnlyMatching, offset + span.Start, span.Start + 1);
                            await WriteAsync(value, null).ConfigureAwait(false);
                        } while (Output.CanAcceptMore && occurrences.MoveNext());
                    }
                    else if (Output.CanAcceptMore)
                        await WriteAsync(new LineInfo(_lineNumber, line, LineKind.Matching,
                            offset, positioned?.Current.Start + 1), positioned).ConfigureAwait(false);
                    // Plain line output only needs the first match. Complete the same
                    // cursor for --stats unless the printer already consumed it.
                    if (groups.Stats != null && !highlight && occurrences != null && !_onlyMatching && !owner.PrintEachMatch && owner._replacement == null)
                        while (Output.CanAcceptMore && occurrences.MoveNext())
                            cancellationToken.ThrowIfCancellationRequested();
                    _after = trailing ? _after - 1 : owner._afterContext;
                }
                else if (Binary)
                {
                    Completed = _after > 0 || owner._args.Passthru || stop;
                    return;
                }
                else if (_after > 0 && (!owner._args.StopOnNonmatch || stop) || owner._args.Passthru)
                {
                    await WriteAsync(new LineInfo(_lineNumber, line, LineKind.Context, offset, null), positioned).ConfigureAwait(false);
                    if (_after > 0)
                        _after--;
                }
                else if (_beforeLimit > 0)
                {
                    byte[]? reuse = null;
                    if (_before.Count == _beforeLimit)
                    {
                        var evicted = _before.Dequeue();
                        Release(evicted);
                        reuse = evicted.Content;
                    }
                    if (_before.Count == _before.EnsureCapacity(0))
                    {
                        // Include both arrays while Queue grows; keep this charge until disposal.
                        var capacity = Math.Max(4L, 2L * _before.Count);
                        var memory = 96L * capacity;
                        budget.Charge(memory - _queueMemory);
                        _queueMemory = memory;
                    }
                    var retained = 2L * line.Length;
                    budget.Charge(retained);
                    _retainedMemory += retained;
                    var counts = positioned == null ? null : MatchCounts.Capture(positioned, budget, line.Length, cancellationToken);
                    _retainedMemory += counts?.ReservedBytes ?? 0;
                    _before.Enqueue(new BufferedLine(_lineNumber, offset, ContextBuffer.Copy(line.Span, reuse), counts));
                }
                Completed = !Output.CanAcceptMore
                    || stop
                    || !owner._args.Passthru && owner._maxMatches > 0 && _matches >= owner._maxMatches && _after == 0;
            }
            finally
            {
                budget.Release(lineMemory);
            }

            async ValueTask WriteAsync(LineInfo value, IEnumerator<MatchSpan>? positioned)
            {
                using var temporary = budget.BeginTemporaryAllocation();
                using var context = value.Kind == LineKind.Context && owner._args.InvertMatch && positioned == null &&
                    (groups.Events != null || owner._replacement != null)
                    ? value.Counts?.Spans.GetEnumerator() ?? patterns.EnumerateLineMatches(value.Content, cancellationToken).GetEnumerator()
                    : null;
                if (context?.MoveNext() == true)
                    positioned = context;
                if (groups.Events is { } events)
                {
                    Output = await events.WriteRecordAsync(value, positioned, 1).ConfigureAwait(false);
                    return;
                }
                if (owner._replacement is { } replacement && positioned != null)
                {
                    Output = await owner.WriteReplacementsAsync(host, path, value, groups, budget,
                        replacement, positioned, _onlyMatching, multilineOffsets: false, cancellationToken).ConfigureAwait(false);
                    return;
                }
                if (owner.PrintEachMatch && positioned != null)
                {
                    Output = await owner.WriteVimMatchesAsync(host, path, value, groups, budget,
                        positioned, multilineOffsets: false, cancellationToken).ConfigureAwait(false);
                    return;
                }
                if (owner.Color && positioned != null)
                    value = value with { Counts = MatchCounts.Capture(positioned, budget, value.Content.Length, cancellationToken) };
                Output = await owner.WriteOutputLineAsync(host, path, value, groups, budget, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        public async ValueTask FinishAsync(CancellationToken cancellationToken)
        {
            if (Binary && HasMatch && Output.CanAcceptMore && !owner._args.JsonOutput)
                Output = await owner.WriteBinaryMatchAsync(host, path, input.NulOffset,
                    _separateBinaryGroup, budget, cancellationToken).ConfigureAwait(false);
        }

        private void Release(BufferedLine line)
        {
            var bytes = 2L * line.Content.Length + (line.Counts?.ReservedBytes ?? 0);
            _retainedMemory -= bytes;
            budget.Release(bytes);
        }

        public void Dispose()
        {
            budget.Release(_retainedMemory + _queueMemory);
            _retainedMemory = 0;
            _queueMemory = 0;
            _before.Clear();
        }
    }
}
