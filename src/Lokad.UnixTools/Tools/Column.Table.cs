using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tools;

public sealed partial class Column
{
    [Flags]
    private enum Style : byte
    {
        None = 0, Hidden = 1, Right = 2, Ordered = 4, Truncate = 8, Wrap = 16, NoExtreme = 32,
        Flexible = Truncate | Wrap | NoExtreme
    }

    private async Task<bool> RenderTableAsync(IReadOnlyList<ColumnRow> rows, ColumnRow? heading, List<int> widths, ShellOutputBuffer output,
        ShellDiagnosticWriter diagnostics, MemoryCapacity memory, CancellationToken token)
    {
        if (rows.Count == 0)
            return true;
        string[] names;
        Dictionary<string, int>? byName = null;
        Style[] styles;
        try
        {
            // WidthMemoryBytes includes the style and order arrays. Prepay extra columns
            // introduced by headings, name slices and the optional JSON key copies.
            var count = heading?.Fields.Count ?? (_args.Names is { } headings
                ? headings.AsSpan().Count(',') + 1 : _args.Definitions.Length);
            var length = (long)(heading?.Text.Length ?? _args.Names?.Length ?? 0);
            foreach (var definition in _args.Definitions)
                length += definition.Length;
            memory.Grow((long)count * (96 + WidthMemoryBytes) + 4L * length);
            if (_args.Json)
                memory.Grow(64 + 2L * (_args.TableName?.Length ?? 0));
            names = _args.Names?.Split(',') ?? new string[count];
            styles = new Style[Math.Max(widths.Count, count)];
            if (heading is { } first)
            {
                for (var index = 0; index < count; index++)
                    names[index] = Field(first, index).ToString();
            }
            for (var index = 0; index < _args.Definitions.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                var definition = _args.Definitions[index].AsSpan();
                names[index] = "";
                foreach (var range in definition.Split(','))
                {
                    var property = definition[range];
                    var equals = property.IndexOf('=');
                    var key = equals < 0 ? property : property[..equals];
                    switch (key)
                    {
                        case "name" when equals >= 0: names[index] = property[(equals + 1)..].ToString(); break;
                        case "right": styles[index] |= Style.Right; break;
                        case "hidden": styles[index] |= Style.Hidden; break;
                        case "wrap": styles[index] |= Style.Wrap; break;
                        case "noextreme" or "noextremes": styles[index] |= Style.NoExtreme; break;
                        case "trunc": styles[index] |= Style.Truncate; break;
                    }
                }
            }
            if (names.Length > 0 && (_args.Order != null || _args.Hide != null || _args.Right != null ||
                _args.NoExtreme != null || _args.Truncate != null || _args.Wrap != null || _args.Tree != null))
            {
                memory.Grow(128 + 48L * names.Length);
                byName = new Dictionary<string, int>(names.Length, StringComparer.Ordinal);
                for (var index = 0; index < names.Length; index++)
                {
                    token.ThrowIfCancellationRequested();
                    byName.TryAdd(names[index], index);
                }
            }
        }
        catch (MemoryBudgetExceededException)
        {
            return await FailAsync("shared memory budget exhausted").ConfigureAwait(false);
        }

        if (_args.Json && names.Length < widths.Count)
        {
            var line = 2;
            while (line - 2 < rows.Count && rows[line - 2].Fields.Count <= names.Length)
                line++;
            return await FailAsync($"line {line}: for JSON the name of the column {names.Length + 1} is required")
                .ConfigureAwait(false);
        }

        var missing = _args.Json ? Array.IndexOf(names, "") : -1;
        if (missing >= 0)
            return await FailAsync($"for JSON the name of the column {missing + 1} is required").ConfigureAwait(false);

        var header = !_args.NoHeadings && names.Length != 0 && !_args.Json;
        while (widths.Count < names.Length)
            widths.Add(0);
        for (var index = 0; index < names.Length; index++)
        {
            if (header)
                widths[index] = Math.Max(widths[index], TextDisplayWidth.Measure(names[index]));
        }

        // All selectors refer to original indices, regardless of display order or visibility.
        var order = new int[widths.Count];
        var visible = 0;
        if (!Apply(_args.Hide, Style.Hidden, out var error)
            || !Apply(_args.Right, Style.Right, out error)
            || !Apply(_args.NoExtreme, Style.NoExtreme, out error)
            || !Apply(_args.Truncate, Style.Truncate, out error)
            || !Apply(_args.Wrap, Style.Wrap, out error)
            || !Apply(_args.Order, Style.Ordered, out error))
            return await FailAsync(error).ConfigureAwait(false);
        for (var i = 0; i < widths.Count; i++)
            Mark(i, Style.Ordered);

        if (_args.Tree != null && _args.TreeId != null && _args.TreeParent != null)
        {
            if (!TrySelector(_args.Tree, out var tree))
                return await FailAsync($"undefined column name '{_args.Tree}'").ConfigureAwait(false);
            if (!TrySelector(_args.TreeId, out var id))
                return await FailAsync($"undefined column name '{_args.TreeId}'").ConfigureAwait(false);
            if (!TrySelector(_args.TreeParent, out var parent))
                return await FailAsync($"undefined column name '{_args.TreeParent}'").ConfigureAwait(false);
            try
            {
                rows = ArrangeTree(rows, id, parent, tree, !_args.Json && (styles[tree] & Style.Hidden) == 0,
                    widths, memory, token);
            }
            catch (MemoryBudgetExceededException)
            {
                return await FailAsync("shared memory budget exhausted").ConfigureAwait(false);
            }
            if ((styles[tree] & Style.Wrap) != 0)
                styles[tree] = styles[tree] & ~Style.Wrap | Style.Truncate;
        }

        if (!_args.Json)
        {
            if (_args.MaxOut || styles.Any(style => (style & Style.Flexible) != 0))
            {
                try
                {
                    memory.Grow(64L * widths.Count);
                    FitWidths(rows, header ? names : [], widths, styles, order.AsSpan(0, visible), token);
                }
                catch (MemoryBudgetExceededException)
                {
                    return await FailAsync("shared memory budget exhausted").ConfigureAwait(false);
                }
            }
            await WriteTableAsync(rows, header ? names : [], widths, styles, order, visible, output, token)
                .ConfigureAwait(false);
        }
        else
        {
            for (var index = 0; index < names.Length; index++)
                names[index] = names[index].ToLowerInvariant();
            await output.WriteUtf8Async("{\n   ".AsMemory()).ConfigureAwait(false);
            await output.WriteJsonStringAsync((_args.TableName ?? "table").ToLowerInvariant().AsMemory()).ConfigureAwait(false);
            await output.WriteUtf8Async(": [\n      ".AsMemory()).ConfigureAwait(false);
            for (var rowIndex = 0; rowIndex < rows.Count && output.IsOpen; rowIndex++)
            {
                token.ThrowIfCancellationRequested();
                var depth = rows[rowIndex].Branch?.Depth ?? 0;
                var first = rowIndex == 0 || depth > (rows[rowIndex - 1].Branch?.Depth ?? 0);
                await output.WriteUtf8Async((first ? "{\n" : ",{\n").AsMemory()).ConfigureAwait(false);
                for (var column = 0; column < visible && output.IsOpen; column++)
                {
                    var index = order[column];
                    var text = Field(rows[rowIndex], index);
                    if (column != 0)
                        await output.WriteUtf8Async(",\n".AsMemory()).ConfigureAwait(false);
                    await IndentAsync(9 + 6 * depth).ConfigureAwait(false);
                    await output.WriteJsonStringAsync(names[index].AsMemory()).ConfigureAwait(false);
                    await output.WriteUtf8Async(": ".AsMemory()).ConfigureAwait(false);
                    if (text.IsEmpty)
                        await output.WriteUtf8Async("null".AsMemory()).ConfigureAwait(false);
                    else
                        await output.WriteJsonStringAsync(text).ConfigureAwait(false);
                }
                var next = rowIndex + 1 == rows.Count ? 0 : rows[rowIndex + 1].Branch?.Depth ?? 0;
                if (next > depth)
                {
                    if (visible != 0)
                        await output.WriteByteAsync((byte)',').ConfigureAwait(false);
                    await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
                    await IndentAsync(9 + 6 * depth).ConfigureAwait(false);
                    await output.WriteUtf8Async("\"children\": [\n".AsMemory()).ConfigureAwait(false);
                    await IndentAsync(6 + 6 * next).ConfigureAwait(false);
                }
                else
                {
                    while (output.IsOpen)
                    {
                        token.ThrowIfCancellationRequested();
                        await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
                        await IndentAsync(6 + 6 * depth).ConfigureAwait(false);
                        await output.WriteByteAsync((byte)'}').ConfigureAwait(false);
                        if (depth == next)
                            break;
                        depth--;
                        await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
                        await IndentAsync(9 + 6 * depth).ConfigureAwait(false);
                        await output.WriteByteAsync((byte)']').ConfigureAwait(false);
                    }
                }
                await output.FlushIfFullAsync().ConfigureAwait(false);
            }
            await output.WriteUtf8Async("\n   ]\n}\n".AsMemory()).ConfigureAwait(false);
        }
        await output.FlushAsync().ConfigureAwait(false);
        return !output.Result.IsError;

        ValueTask IndentAsync(int count) => output.WriteRepeatedByteAsync((byte)' ', count);

        async Task<bool> FailAsync(string reason)
        {
            await diagnostics.WriteAsync($"column: {reason}\n", token).ConfigureAwait(false);
            return false;
        }

        void Mark(int index, Style style)
        {
            if (style == Style.Ordered && (styles[index] & (Style.Hidden | Style.Ordered)) == 0)
                order[visible++] = index;
            styles[index] |= style;
        }

        bool Apply(string? selection, Style style, out string error)
        {
            error = "";
            if (selection == null)
                return true;
            foreach (var range in selection.AsSpan().Split(','))
            {
                token.ThrowIfCancellationRequested();
                var item = selection.AsSpan(range);
                if (item is "0" or "-")
                {
                    for (var i = item is "-" ? names.Length : 0; i < widths.Count; i++)
                        Mark(i, style);
                    continue;
                }
                if (TrySelector(item, out var selected))
                {
                    Mark(selected, style);
                    continue;
                }
                var dash = item.IndexOf('-');
                if (dash > 0 && TryIndex(item[..dash], out var first) && TryIndex(item[(dash + 1)..], out var last)
                    && last >= first)
                {
                    for (var i = first; i <= last; i++)
                        Mark(i, style);
                }
                else
                {
                    error = $"undefined column name '{item}'";
                    return false;
                }
            }
            return true;
        }

        bool TrySelector(ReadOnlySpan<char> item, out int index)
        {
            // The first matching heading wins, even when it looks numeric.
            if (byName != null && byName.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(item, out index))
                return true;
            return TryIndex(item, out index);
        }

        bool TryIndex(ReadOnlySpan<char> item, out int index)
        {
            if (!int.TryParse(item, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out index))
                return false;
            index = index < 0 ? widths.Count + index : index - 1;
            return (uint)index < widths.Count;
        }
    }
}
