using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tools;

public sealed partial class Ls
{
    private bool MultiEntry => _presentation.Layout is Layout.Commas or Layout.Across or Layout.Vertical;
    private bool NeedsWidths => MultiEntry || _order == Order.Width;

    // Sort keys exclude indicators. Column placement includes them.
    private readonly record struct Label(ReadOnlyMemory<byte> Bytes, int Width, bool Quoted);
    private readonly record struct Cell(Label Label, byte Indicator)
    {
        public int Width => Label.Width + (Indicator == 0 ? 0 : 1);
    }

    private Label Measure(ReadOnlyMemory<byte> name, MemoryCapacity memory)
    {
        var display = Display(name);
        if (!display.Equals(name))
            memory.Grow(32L + display.Length);
        var width = TextDisplayWidth.Measure(display.Span);
        return new Label(display, width, display.Length > name.Length);
    }

    private async ValueTask WriteRowsAsync(ShellOutputBuffer output, int count, Func<int, Cell> get,
        IMemoryBudget budget, CancellationToken token)
    {
        if (count == 0)
            return;

        var terminator = _args.Zero ? (byte)0 : (byte)'\n';
        var limit = _presentation.Width;
        var commas = _presentation.Layout == Layout.Commas;
        if (commas || limit == 0)
        {
            ulong position = 0;
            for (var index = 0; index < count && output.IsOpen; index++)
            {
                token.ThrowIfCancellationRequested();
                var cell = get(index);
                if (index != 0)
                {
                    if (commas)
                        await output.WriteByteAsync((byte)',').ConfigureAwait(false);
                    if (limit != 0 && position + 2 + (ulong)cell.Width >= limit)
                    {
                        await output.WriteByteAsync(terminator).ConfigureAwait(false);
                        position = 0;
                    }
                    else
                    {
                        await output.WriteRepeatedByteAsync((byte)' ', commas ? 1 : 2).ConfigureAwait(false);
                        position += 2;
                    }
                }
                await WriteCellAsync(cell).ConfigureAwait(false);
                position += (ulong)cell.Width;
            }
            await output.WriteByteAsync(terminator).ConfigureAwait(false);
            return;
        }

        // Conditional quoting aligns the first character inside each quoted
        // name with the unquoted names in the same listing.
        var alignQuotes = false;
        if (_presentation.Style is ListingStyle.Shell or ListingStyle.ShellEscape or ListingStyle.QuoteMaybe)
        {
            for (var i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                if (get(i).Label.Quoted)
                {
                    alignQuotes = true;
                    break;
                }
            }
        }
        var vertical = _presentation.Layout == Layout.Vertical;
        var maximum = (int)Math.Min((ulong)count, (limit - 1) / 3 + 1);
        using var memory = budget.Reserve(32L + (long)maximum * sizeof(int));
        var widths = new int[maximum];
        var columns = FitColumns(count, limit, vertical, widths, WidthAt, token);
        var rows = 1 + (count - 1) / columns;
        for (var row = 0; row < rows && output.IsOpen; row++)
        {
            ulong position = 0;
            for (var col = 0; col < columns && output.IsOpen; col++)
            {
                token.ThrowIfCancellationRequested();
                var index = vertical ? col * rows + row : row * columns + col;
                if (index >= count)
                    break;
                var cell = get(index);
                var pad = alignQuotes && !cell.Label.Quoted;
                if (pad)
                    await output.WriteByteAsync((byte)' ').ConfigureAwait(false);
                await WriteCellAsync(cell).ConfigureAwait(false);
                if (col + 1 == columns || index + (vertical ? rows : 1) >= count)
                    break;
                var target = position + (ulong)widths[col];
                position += (ulong)cell.Width + (pad ? 1UL : 0UL);
                var tab = _presentation.TabSize;
                if (tab > 0 && (position + 1) / tab < target / tab)
                {
                    var tabs = target / tab - position / tab;
                    await output.WriteRepeatedByteAsync((byte)'\t', (int)tabs).ConfigureAwait(false);
                    position = target / tab * tab;
                }
                await output.WriteRepeatedByteAsync((byte)' ', (int)(target - position)).ConfigureAwait(false);
                position = target;
            }
            await output.WriteByteAsync(terminator).ConfigureAwait(false);
        }

        async ValueTask WriteCellAsync(Cell cell)
        {
            await output.WriteAsync(cell.Label.Bytes).ConfigureAwait(false);
            if (cell.Indicator != 0)
                await output.WriteByteAsync(cell.Indicator).ConfigureAwait(false);
        }

        int WidthAt(int index)
        {
            var cell = get(index);
            return cell.Width + (alignQuotes && !cell.Label.Quoted ? 1 : 0);
        }
    }

    // Reuse a single candidate's widths. GNU starts each column at three
    // cells and checks the right margin whenever an entry widens one.
    internal static int FitColumns(int count, ulong limit, bool vertical, int[] widths,
        Func<int, int> widthAt, CancellationToken token)
    {
        var maximum = widths.Length;
        if (!vertical && maximum > 1)
        {
            // In any run of k consecutive entries each of the k columns
            // occurs once. At most two cells of padding can disappear in
            // the last column. A run too wide even with that saving rules
            // out k and every larger candidate, irrespective of alignment.
            // Keep GNU's initial three-cell widths when no column grows.
            var bound = Math.Max(limit - 1, 3UL * (ulong)maximum);
            ulong sum = 0;
            var start = 0;
            for (var end = 0; end < count && maximum > 1; end++)
            {
                token.ThrowIfCancellationRequested();
                sum += Math.Max(3UL, (ulong)widthAt(end) + 2);
                while (sum - 2 > bound)
                {
                    if (start == end)
                        return 1;
                    maximum = Math.Min(maximum, end - start);
                    sum -= Math.Max(3UL, (ulong)widthAt(start++) + 2);
                }
            }
        }
        for (var candidate = maximum; candidate > 1; candidate--)
        {
            token.ThrowIfCancellationRequested();
            var height = 1 + (count - 1) / candidate;
            if (vertical)
                candidate = 1 + (count - 1) / height;
            widths.AsSpan(0, candidate).Fill(3);
            var total = 3UL * (ulong)candidate;
            var fits = true;
            for (var index = 0; index < count; index++)
            {
                token.ThrowIfCancellationRequested();
                var col = vertical ? index / height : index % candidate;
                var width = widthAt(index) + (col + 1 == candidate ? 0 : 2);
                if (width <= widths[col])
                    continue;
                total += (ulong)(width - widths[col]);
                if (total >= limit)
                {
                    fits = false;
                    break;
                }
                widths[col] = width;
            }
            if (fits)
                return candidate;
        }
        return 1;
    }
}
