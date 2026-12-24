using Lokad.UnixTools.Helpers;

namespace Lokad.UnixTools.Tools;

public sealed partial class Column
{
    private static ReadOnlyMemory<char> Field(ColumnRow row, int index)
    {
        if (index >= row.Fields.Count)
            return default;
        var field = row.Fields[index];
        return row.Text.AsMemory(field.Start, field.Length);
    }

    private readonly record struct Candidate(int Index, int Position, int Minimum, int Indent, double Mean, double Deviation)
    {
        public bool Variable => Deviation > Mean * 0.45;
    }

    private void FitWidths(IReadOnlyList<ColumnRow> rows, string[] headings, List<int> widths,
        Style[] styles, ReadOnlySpan<int> order, CancellationToken token)
    {
        var total = (long)TextDisplayWidth.Measure(_outputSeparator) * (order.Length - 1);
        for (var position = 0; position < order.Length; position++)
        {
            var index = order[position];
            if (_args.WrapSeparator is { } separator && (styles[index] & Style.Wrap) != 0)
            {
                var width = index < headings.Length ? TextDisplayWidth.Measure(headings[index]) : 0;
                foreach (var row in rows)
                {
                    token.ThrowIfCancellationRequested();
                    var cell = Field(row, index).Span;
                    foreach (var range in cell.Split(separator))
                        width = Math.Max(width, TextDisplayWidth.Measure(cell[range]));
                }
                widths[index] = width;
            }
            total += widths[index];
        }
        var excess = total - _outputWidth;
        if (_outputWidth == 0 || order.IsEmpty)
            return;
        if (excess <= 0)
        {
            if (_args.MaxOut)
            {
                // Divide unused cells evenly. Remainders go to the rightmost visible columns.
                var spare = (int)-excess;
                for (var position = 0; position < order.Length; position++)
                {
                    var extra = spare / (order.Length - position);
                    widths[order[position]] += extra;
                    spare -= extra;
                }
            }
            return;
        }

        // libsmartcols gives the most variable column priority. The final
        // column can give up alignment space even if its text is not clipped.
        var candidates = new List<Candidate>(order.Length);
        for (var position = 0; position < order.Length; position++)
        {
            var index = order[position];
            var minimum = index < headings.Length ? Math.Max(1, TextDisplayWidth.Measure(headings[index])) : 1;
            if (widths[index] <= minimum || index + 1 != widths.Count
                && (styles[index] & Style.Flexible) == 0)
                continue;
            var count = 0;
            var indent = 0;
            var mean = 0.0;
            var squares = 0.0;
            foreach (var row in rows)
            {
                token.ThrowIfCancellationRequested();
                if (row.Branch is { } branch && branch.Index == index)
                    indent = Math.Max(indent, branch.Depth * 2);
                var width = row.Width(index);
                var delta = width - mean;
                mean += delta / ++count;
                squares += delta * (width - mean);
            }
            var deviation = count > 1 ? Math.Sqrt(squares / (count - 1)) : 0;
            candidates.Add(new Candidate(index, position, minimum, indent, mean, deviation));
        }
        candidates.SortWithCancellation((a, b) =>
        {
            var comparison = b.Deviation.CompareTo(a.Deviation);
            if (comparison == 0)
                comparison = widths[b.Index].CompareTo(widths[a.Index]);
            return comparison != 0 ? comparison : b.Position.CompareTo(a.Position);
        }, token);
        if (candidates.Count == 0)
            return;

        var first = candidates[0];
        var typical = Math.Max(first.Minimum, (int)Math.Min(int.MaxValue, first.Mean + first.Deviation));
        if (widths[first.Index] > typical)
        {
            var reduction = (int)Math.Min(excess, widths[first.Index] - typical);
            widths[first.Index] -= reduction;
            excess -= reduction;
        }
        Reduce(variableOnly: true);
        Reduce(variableOnly: false);

        void Reduce(bool variableOnly)
        {
            // Spend three cells from the first column and one from each
            // remaining eligible column per round. Skip whole rounds so a
            // single very wide field cannot force one iteration per cell.
            while (excess > 0)
            {
                token.ThrowIfCancellationRequested();
                var weight = 0L;
                var rounds = int.MaxValue;
                var reducible = excess;
                foreach (var candidate in candidates)
                {
                    if (variableOnly && !candidate.Variable)
                        continue;
                    // libsmartcols stops shrinking a tree column once the
                    // entire table fits inside the deepest branch prefix.
                    var room = widths[candidate.Index] - candidate.Minimum;
                    if (room == 0 || _outputWidth + excess <= candidate.Indent)
                        continue;
                    reducible = Math.Min(reducible, _outputWidth + excess - candidate.Indent);
                    var step = candidate.Index == first.Index ? 3 : 1;
                    weight += step;
                    rounds = Math.Min(rounds, room / step);
                }
                if (weight == 0)
                    return;
                rounds = Math.Max(1, (int)Math.Min(rounds, reducible / weight));
                foreach (var candidate in candidates)
                {
                    if (variableOnly && !candidate.Variable)
                        continue;
                    var step = candidate.Index == first.Index ? 3L : 1L;
                    if (_outputWidth + excess <= candidate.Indent)
                        continue;
                    var available = widths[candidate.Index] - candidate.Minimum;
                    var reduction = (int)Math.Min(Math.Min(excess, available), rounds * step);
                    widths[candidate.Index] -= reduction;
                    excess -= reduction;
                    if (excess == 0)
                        return;
                }
            }
        }
    }

    private async Task WriteTableAsync(IReadOnlyList<ColumnRow> rows, string[] headings, List<int> widths,
        Style[] styles, int[] order, int visible, ShellOutputBuffer output, CancellationToken token)
    {
        // Rows are in depth-first order. Reuse the ancestor markers and
        // change only the final pair when descending or returning to a sibling.
        char[]? indent = null;
        var pendingCells = new (int Offset, int Width)[visible];
        for (var rowIndex = headings.Length > 0 ? -1 : 0; rowIndex < rows.Count && output.IsOpen; rowIndex++)
        {
            var continuation = false;
            bool pending;
            do
            {
                token.ThrowIfCancellationRequested();
                pending = false;
                for (var column = 0; column < visible && output.IsOpen; column++)
                {
                    var index = order[column];
                    var style = styles[index];
                    var width = widths[index];
                    var cell = rowIndex < 0
                        ? index < headings.Length ? headings[index].AsMemory() : default
                        : Field(rows[rowIndex], index);
                    var branch = rowIndex >= 0 && !continuation ? rows[rowIndex].Branch : null;
                    var prefix = branch != null && branch.Index == index ? branch.Depth * 2 : 0;
                    var offset = continuation ? pendingCells[column].Offset : 0;
                    var text = offset >= 0 ? cell[offset..] : default;
                    var used = continuation ? pendingCells[column].Width :
                        rowIndex >= 0 ? rows[rowIndex].Width(index) : TextDisplayWidth.Measure(text.Span);
                    var remainingWidth = 0;
                    var next = -1;
                    if (rowIndex >= 0 && offset >= 0 && (style & Style.Wrap) != 0 && _args.WrapSeparator is { } separator)
                    {
                        var end = text.Span.IndexOf(separator, StringComparison.Ordinal);
                        if (end >= 0)
                        {
                            next = offset + end + separator.Length;
                            text = text[..end];
                        }
                        used = TextDisplayWidth.Measure(text.Span);
                    }
                    else if (used > width && (style & (Style.Wrap | Style.Truncate)) != 0)
                    {
                        var wrapping = (style & Style.Truncate) == 0;
                        var previous = used;
                        var length = PrefixLength(text.Span, Math.Max(0, width - prefix), wrapping, out used);
                        used += Math.Min(prefix, width);
                        text = text[..length];
                        if (wrapping && offset + length < cell.Length)
                        {
                            next = offset + length;
                            remainingWidth = previous - used;
                        }
                    }
                    pendingCells[column] = (next, remainingWidth);
                    pending |= next >= 0;
                    var padding = Math.Max(0, width - used);
                    var right = !continuation && (prefix != 0 || !text.IsEmpty) && (style & Style.Right) != 0;
                    if (right)
                        await output.WriteRepeatedByteAsync((byte)' ', padding).ConfigureAwait(false);
                    if (prefix != 0 && branch != null)
                    {
                        indent ??= new char[rows.Count * 2];
                        indent[prefix - 2] = branch.HasSibling ? '├' : '└';
                        indent[prefix - 1] = '─';
                        await output.WriteUtf8Async(indent.AsMemory(0, Math.Min(prefix, used))).ConfigureAwait(false);
                        indent[prefix - 2] = branch.HasSibling ? '│' : ' ';
                        indent[prefix - 1] = ' ';
                    }
                    await output.WriteUtf8Async(text).ConfigureAwait(false);
                    var last = column + 1 == visible;
                    if (last && !_args.MaxOut)
                        continue;
                    if (!right && used > width && ((style & Style.Flexible) == Style.NoExtreme ||
                        last && (style & Style.Flexible) == 0))
                    {
                        // An outlier keeps its full text. Repeat the empty cells,
                        // including custom separators, up to the following column.
                        await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
                        for (var previous = 0; previous <= column && output.IsOpen; previous++)
                        {
                            token.ThrowIfCancellationRequested();
                            await output.WriteRepeatedByteAsync((byte)' ', widths[order[previous]]).ConfigureAwait(false);
                            if (previous + 1 != visible)
                                await output.WriteUtf8Async(_outputSeparator.AsMemory()).ConfigureAwait(false);
                        }
                        continue;
                    }
                    if (!right)
                        await output.WriteRepeatedByteAsync((byte)' ', padding).ConfigureAwait(false);
                    if (!last)
                        await output.WriteUtf8Async(_outputSeparator.AsMemory()).ConfigureAwait(false);
                }
                await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
                await output.FlushIfFullAsync().ConfigureAwait(false);
                continuation = true;
            } while (pending && output.IsOpen);
        }

        static int PrefixLength(ReadOnlySpan<char> text, int limit, bool wrapping, out int used)
        {
            used = 0;
            var length = 0;
            foreach (var rune in text.EnumerateRunes())
            {
                var width = System.Text.Rune.IsControl(rune) ? 0 : TextDisplayWidth.GetWidth(rune);
                // Let an indivisible wide glyph occupy its own continuation.
                // A wrap must always advance and never drop the rest of the cell.
                if (width > 0 && width > limit - used && (!wrapping || used != 0))
                    break;
                used += width;
                length += rune.Utf16SequenceLength;
            }
            return length;
        }
    }
}
