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
        Rg owner, IShellHost host, ReadOnlyMemory<byte> path,
        PatternSet patterns, SearchBudget budget, ContextGroups groups, bool binary) : IDisposable
    {
        private readonly Queue<LineInfo> _before = new();
        private readonly bool _onlyMatching = owner._args.OnlyMatching && !owner._args.InvertMatch;
        private readonly int _beforeLimit = binary || owner._args.Quiet || owner._args.ListFilesWithMatches
            ? 0 : owner._beforeContext;
        private int _after;
        private int _lineNumber;
        private int _matches;
        private long _bytes;
        private long? _nulOffset;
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
            if (binary && _nulOffset == null && line.Span.IndexOf((byte)0) is var nul && nul >= 0)
                _nulOffset = _bytes + nul;
            _bytes += line.Length;
            _lineNumber++;

            var lineMemory = SearchBudget.GetLineMemoryBytes(1, line.Length);
            budget.Charge(lineMemory);
            try
            {
                using var occurrences = _onlyMatching && !owner._args.Quiet && !binary && !owner._args.ListFilesWithMatches
                    ? patterns.EnumerateOnlyMatches(line, cancellationToken).GetEnumerator() : null;
                var matched = (owner._maxMatches <= 0 || _matches < owner._maxMatches)
                    && (occurrences?.MoveNext() ?? owner.IsLineMatch(line, patterns, cancellationToken));
                if (matched)
                {
                    _matches++;
                    if (owner._args.Quiet || binary || owner._args.ListFilesWithMatches)
                    {
                        Completed = true;
                        return;
                    }
                    while (Output.CanAcceptMore && _before.TryDequeue(out var before))
                    {
                        await WriteAsync(before).ConfigureAwait(false);
                        Release(before.Content.Length);
                    }
                    if (Output.CanAcceptMore && occurrences != null)
                    {
                        do
                        {
                            await WriteAsync(new LineInfo(_lineNumber, occurrences.Current, LineKind.OnlyMatching)).ConfigureAwait(false);
                        } while (Output.CanAcceptMore && occurrences.MoveNext());
                    }
                    else if (Output.CanAcceptMore)
                        await WriteAsync(new LineInfo(_lineNumber, line, LineKind.Matching)).ConfigureAwait(false);
                    _after = owner._afterContext;
                }
                else if (_after > 0)
                {
                    await WriteAsync(new LineInfo(_lineNumber, line, LineKind.Context)).ConfigureAwait(false);
                    _after--;
                }
                else if (_beforeLimit > 0)
                {
                    if (_before.Count == _beforeLimit)
                        Release(_before.Dequeue().Content.Length);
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
                    _before.Enqueue(new LineInfo(_lineNumber, line.ToArray(), LineKind.Context));
                }
                Completed = !Output.CanAcceptMore
                    || owner._maxMatches > 0 && _matches >= owner._maxMatches && _after == 0;
            }
            finally
            {
                budget.Release(lineMemory);
            }

            async ValueTask WriteAsync(LineInfo value)
            {
                Output = await owner.WriteOutputLineAsync(host, path, value, groups, budget, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        public async ValueTask FinishAsync(CancellationToken cancellationToken)
        {
            if (!HasMatch || !Output.CanAcceptMore || owner._args.Quiet)
                return;
            var display = path.IsEmpty ? StandardInputName : path;
            if (owner._args.ListFilesWithMatches)
                Output = await owner.WriteFileNameAsync(host, display, budget, cancellationToken).ConfigureAwait(false);
            else if (binary)
                Output = await owner.WriteBinaryMatchAsync(host, display, _nulOffset, budget, cancellationToken).ConfigureAwait(false);
        }

        private void Release(int length)
        {
            var bytes = 2L * length;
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
