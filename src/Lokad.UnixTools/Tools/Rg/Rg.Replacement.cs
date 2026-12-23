using System.Text;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools.Rg;

public sealed partial class Rg
{
    // One compiled template per invocation. Insertions index the compacted literal
    // bytes, so each match can be expanded directly into the caller's budgeted buffer.
    private sealed class Replacement(ReadOnlyMemory<byte> literals, IReadOnlyList<int> insertions)
    {
        public static bool TryCompile(string value, out Replacement? replacement)
        {
            replacement = null;
            var bytes = Encoding.UTF8.GetBytes(value);
            var positions = new List<int>();
            var length = 0;
            for (var index = 0; index < bytes.Length; index++)
            {
                if (bytes[index] == '$' && index + 1 < bytes.Length)
                {
                    if (bytes[index + 1] == '$')
                    {
                        bytes[length++] = (byte)'$';
                        index++;
                        continue;
                    }
                    var braced = bytes[index + 1] == '{';
                    var start = index + (braced ? 2 : 1);
                    var end = start;
                    if (braced)
                    {
                        var close = bytes.AsSpan(start).IndexOf((byte)'}');
                        if (close >= 0)
                            end += close;
                    }
                    else
                    {
                        while (end < bytes.Length && (bytes[end] == '_' || char.IsAsciiLetterOrDigit((char)bytes[end])))
                            end++;
                    }
                    if (end > start)
                    {
                        if (bytes.AsSpan(start, end - start).ContainsAnyExcept((byte)'0'))
                            return false;
                        positions.Add(length);
                        index = braced ? end : end - 1;
                        continue;
                    }
                }
                bytes[length++] = bytes[index];
            }
            replacement = new Replacement(bytes.AsMemory(0, length), positions);
            return true;
        }

        public void Append(ByteMemoryBuilder buffer, ReadOnlyMemory<byte> match, CancellationToken token)
        {
            var start = 0;
            foreach (var position in insertions)
            {
                token.ThrowIfCancellationRequested();
                buffer.Append(literals[start..position]).Append(match);
                start = position;
            }
            buffer.Append(literals[start..]);
        }
    }

    // A replacement may change the line length. Only previews and records
    // spanning several lines need the start offsets in the resulting text.
    private sealed class MatchCounts(bool keepOffsets, SearchBudget budget)
    {
        private readonly List<MatchSpan>? _spans = keepOffsets ? [] : null;
        private int _total;
        private int _first;
        private int _offset;
        public int Count { get; private set; }
        public long ReservedBytes { get; private set; }
        public IReadOnlyList<MatchSpan> Spans => _spans ?? throw new InvalidOperationException("Match offsets were not retained.");
        public IEnumerable<int> Starts => Spans.Select(span => span.Start);
        public int Offset => _offset;
        public int First => _first;

        public void Add(MatchSpan span)
        {
            _total++;
            if (_spans == null)
                return;
            if (_spans.Count == _spans.Capacity)
            {
                var bytes = 8L * Math.Max(4L, 2L * _spans.Capacity) + (_spans.Count == 0 ? 128 : 0);
                budget.Charge(bytes);
                ReservedBytes += bytes;
            }
            _spans.Add(span);
        }

        public static MatchCounts Capture(IEnumerator<MatchSpan> positioned, SearchBudget budget, int length, CancellationToken token)
        {
            var counts = new MatchCounts(true, budget);
            do
            {
                token.ThrowIfCancellationRequested();
                if (positioned.Current.Start < length)
                    counts.Add(positioned.Current);
            } while (positioned.MoveNext());
            counts.BeginPart(0, length);
            return counts;
        }

        public void BeginPart(int offset, int length)
        {
            _first += Count;
            _offset = offset;
            Count = _spans == null ? _total : CountBefore(length);
        }

        public int Hidden(int visible) => Count - CountBefore(visible);

        private int CountBefore(int length)
        {
            if (_spans == null)
                return 0;
            var low = _first;
            var high = _spans.Count;
            while (low < high)
            {
                var mid = low + (high - low) / 2;
                if (_spans[mid].Start < _offset + length)
                    low = mid + 1;
                else
                    high = mid;
            }
            return low - _first;
        }
    }

    private async ValueTask<DescriptorWriteResult> WriteVimMatchesAsync(
        IShellHost host, InputName path, LineInfo line, SearchOutput groups, SearchBudget budget,
        IEnumerator<MatchSpan> positioned, bool multilineOffsets, CancellationToken token)
    {
        using var temporary = budget.BeginTemporaryAllocation();
        if (!Color && _args.MaxColumns is not { Bytes: > 0 })
            return await WriteVimLinesAsync(host, path, line, groups, budget, EnumerateSpans().Select(span => span.Start), multilineOffsets, token)
                .ConfigureAwait(false);

        // A preview or omission needs the full match count before the first copy.
        var counts = new MatchCounts(true, budget);
        foreach (var span in EnumerateSpans())
            counts.Add(span);
        return await WriteVimLinesAsync(host, path, line with { Counts = counts }, groups, budget, counts.Starts,
            multilineOffsets, token).ConfigureAwait(false);

        IEnumerable<MatchSpan> EnumerateSpans()
        {
            do
            {
                token.ThrowIfCancellationRequested();
                if (positioned.Current.Start < line.Content.Length)
                    yield return positioned.Current;
            } while (positioned.MoveNext());
        }
    }

    private async ValueTask<DescriptorWriteResult> WriteVimLinesAsync(
        IShellHost host, InputName path, LineInfo line, SearchOutput groups, SearchBudget budget,
        IEnumerable<int> starts, bool multilineOffsets, CancellationToken token)
    {
        // Multiline matches print just the line in which each match starts.
        // Its byte offset denotes the line start for multiline regex searches.
        var number = line.LineNumber;
        var first = 0;
        var end = 0;
        var printed = false;
        var index = 0;
        var result = DescriptorWriteResult.Open;
        foreach (var start in starts)
        {
            token.ThrowIfCancellationRequested();
            while (end <= start && end < line.Content.Length)
            {
                if (end != 0)
                    number++;
                first = end;
                var next = _args.Multiline ? line.Content.Span[first..].IndexOf(Terminator) : -1;
                end = next < 0 ? line.Content.Length : first + next + 1;
                line.Counts?.BeginPart(first, end - first);
            }
            var part = line with
            {
                LineNumber = number,
                Content = line.Content[first..end],
                Column = start - first + 1,
                HighlightIndex = Color ? index : null,
                ByteOffset = line.ByteOffset + (multilineOffsets ? first : start)
            };
            result = await WriteOutputLineAsync(host, path, part, groups, budget, token).ConfigureAwait(false);
            if (!result.CanAcceptMore)
                return result;
            printed = true;
            index++;
        }
        // A sole zero-width match at EOF has no byte column.
        return printed ? result : await WriteOutputLineAsync(host, path, line with { Column = null },
            groups, budget, token).ConfigureAwait(false);
    }

    private async ValueTask<DescriptorWriteResult> WriteReplacementsAsync(
        IShellHost host, InputName path, LineInfo line, SearchOutput groups, SearchBudget budget,
        Replacement replacement, IEnumerator<MatchSpan> positioned, bool onlyMatching, bool multilineOffsets, CancellationToken token)
    {
        using var buffer = new ByteMemoryBuilder(0, budget.MemoryBudget);
        using var temporary = budget.BeginTemporaryAllocation();
        var counts = PrintEachMatch || !onlyMatching && (Color || _args.MaxColumns is { Bytes: > 0 })
            ? new MatchCounts(Color || PrintEachMatch || _args.MaxColumnsPreview || _args.Multiline, budget) : null;
        var previousEnd = 0;
        var delta = 0L;
        var lineNumber = line.LineNumber;
        var result = DescriptorWriteResult.Open;
        do
        {
            token.ThrowIfCancellationRequested();
            var span = positioned.Current;
            if (span.Start == line.Content.Length)
            {
                if (previousEnd == 0)
                    return await WriteOutputLineAsync(host, path, line, groups, budget, token).ConfigureAwait(false);
                break;
            }
            if (onlyMatching && _args.Multiline)
                lineNumber += line.Content.Span[previousEnd..span.Start].Count(Terminator);
            if (!onlyMatching)
                buffer.Append(line.Content[previousEnd..span.Start]);
            var start = buffer.Length;
            replacement.Append(buffer, line.Content.Slice(span.Start, span.Length), token);
            counts?.Add(new MatchSpan(start, buffer.Length - start));
            previousEnd = span.Start + span.Length;
            if (onlyMatching)
            {
                var column = span.Start + delta;
                if (column >= int.MaxValue)
                    throw new ByteMemoryBuilder.LimitExceededException();
                var part = new LineInfo(lineNumber, buffer.ToMemory(), LineKind.OnlyMatching,
                    line.ByteOffset + column, (int)column + 1);
                result = await WritePartsAsync(part).ConfigureAwait(false);
                if (_args.Multiline)
                    lineNumber += part.Content.Span.Count(Terminator);
                delta += buffer.Length - span.Length;
                buffer.Truncate(0);
            }
        } while (result.CanAcceptMore && positioned.MoveNext());

        if (onlyMatching)
            return result;
        buffer.Append(line.Content[previousEnd..]);
        var replaced = line with { Content = buffer.ToMemory(), Counts = counts };
        if (PrintEachMatch && counts != null)
            return await WriteVimLinesAsync(host, path, replaced, groups, budget, counts.Starts, multilineOffsets, token)
                .ConfigureAwait(false);
        return await WritePartsAsync(replaced).ConfigureAwait(false);

        async ValueTask<DescriptorWriteResult> WritePartsAsync(LineInfo record)
        {
            var offset = 0;
            while (_args.Multiline)
            {
                var next = record.Content.Span.IndexOf(Terminator) + 1;
                if (next == 0 || next == record.Content.Length)
                    break;
                counts?.BeginPart(offset, next);
                offset += next;
                var first = record with { Content = record.Content[..next] };
                var written = await WriteOutputLineAsync(host, path, first, groups, budget, token).ConfigureAwait(false);
                if (!written.CanAcceptMore)
                    return written;
                record = record with
                {
                    LineNumber = record.LineNumber + 1,
                    Content = record.Content[next..],
                    ByteOffset = onlyMatching ? record.ByteOffset : record.ByteOffset + next
                };
            }
            counts?.BeginPart(offset, record.Content.Length);
            return await WriteOutputLineAsync(host, path, record, groups, budget, token).ConfigureAwait(false);
        }
    }
}
