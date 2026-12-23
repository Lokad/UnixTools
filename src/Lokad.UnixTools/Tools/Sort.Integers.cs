using Lokad.UnixTools.Helpers;

namespace Lokad.UnixTools.Tools;

public sealed partial class Sort
{
    private readonly record struct IntegerLine(ReadOnlyMemory<byte> Line, int Key, int Index);

    private void OrderIntegers(List<IntegerLine> lines, CancellationToken token)
    {
        if (lines.Count < 2)
            return;
        var reverse = _keys[0].Comparison.Reverse;
        var minimum = int.MaxValue;
        var maximum = int.MinValue;
        foreach (var line in lines)
        {
            token.ThrowIfCancellationRequested();
            minimum = Math.Min(minimum, line.Key);
            maximum = Math.Max(maximum, line.Key);
        }

        // Stable counting sort when the range is dense. At most one counter per record.
        // The nine-digit bound makes all differences representable as signed integers.
        var range = maximum - minimum + 1;
        if (range > lines.Count)
        {
            lines.SortWithCancellation(Compare, token);
            return;
        }

        int Bucket(int key) => reverse ? maximum - key : key - minimum;
        var offsets = new int[range];
        foreach (var line in lines)
        {
            token.ThrowIfCancellationRequested();
            offsets[Bucket(line.Key)]++;
        }
        var position = 0;
        for (var i = 0; i < range; i++)
        {
            token.ThrowIfCancellationRequested();
            var size = offsets[i];
            offsets[i] = position;
            position += size;
        }
        var sorted = new IntegerLine[lines.Count];
        foreach (var line in lines)
        {
            token.ThrowIfCancellationRequested();
            sorted[offsets[Bucket(line.Key)]++] = line;
        }
        for (var i = 0; i < sorted.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            lines[i] = sorted[i];
        }
        if (_stable || _unique)
            return;

        // Equal numeric keys still require the whole-line tie break, including global -r.
        var comparer = Comparer<IntegerLine>.Create(Compare);
        var start = 0;
        foreach (var end in offsets)
        {
            token.ThrowIfCancellationRequested();
            for (var i = start + 1; i < end; i++)
            {
                token.ThrowIfCancellationRequested();
                if (Compare(lines[i - 1], lines[i]) <= 0) continue;
                try { lines.Sort(start, end - start, comparer); }
                catch (InvalidOperationException ex) when (ex.InnerException is OperationCanceledException cancelled)
                {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(cancelled);
                }
                break;
            }
            start = end;
        }

        int Compare(IntegerLine left, IntegerLine right)
        {
            token.ThrowIfCancellationRequested();
            var order = left.Key.CompareTo(right.Key);
            if (order != 0) return reverse ? -order : order;
            if (_stable || _unique) return left.Index.CompareTo(right.Index);
            return _reverse ? right.Line.Span.SequenceCompareTo(left.Line.Span)
                : left.Line.Span.SequenceCompareTo(right.Line.Span);
        }
    }
}
