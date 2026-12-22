using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tools;

public sealed partial class Column
{
    [Flags]
    private enum Style : byte { None = 0, Hidden = 1, Right = 2, Ordered = 4 }

    private async Task<bool> RenderTableAsync(IReadOnlyList<ColumnRow> rows, ColumnRow? heading, List<int> widths, ShellOutputBuffer output,
        ShellDiagnosticWriter diagnostics, MemoryCapacity memory, CancellationToken token)
    {
        if (rows.Count == 0)
            return true;
        string[] names;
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
                    }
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

        if (_args.Json && Array.IndexOf(names, "") is var missing && missing >= 0)
            return await FailAsync($"for JSON the name of the column {missing + 1} is required").ConfigureAwait(false);

        var header = !_args.NoHeadings && names.Length != 0 && !_args.Json;
        while (widths.Count < names.Length)
            widths.Add(0);
        for (var index = 0; index < names.Length; index++)
        {
            if (header)
                widths[index] = Math.Max(widths[index], names[index].Length);
        }

        // All selectors refer to original indices, regardless of display order or visibility.
        var order = new int[widths.Count];
        var visible = 0;
        if (!Apply(_args.Hide, Style.Hidden, out var error)
            || !Apply(_args.Right, Style.Right, out error)
            || !Apply(_args.Order, Style.Ordered, out error))
            return await FailAsync(error).ConfigureAwait(false);
        for (var i = 0; i < widths.Count; i++)
            Mark(i, Style.Ordered);

        if (_args.Json)
        {
            for (var index = 0; index < names.Length; index++)
                names[index] = names[index].ToLowerInvariant();
            await output.WriteUtf8Async("{\n   ".AsMemory()).ConfigureAwait(false);
            await output.WriteJsonStringAsync((_args.TableName ?? "table").ToLowerInvariant().AsMemory()).ConfigureAwait(false);
            await output.WriteUtf8Async(": [\n      ".AsMemory()).ConfigureAwait(false);
        }
        for (var rowIndex = header ? -1 : 0; rowIndex < rows.Count && output.IsOpen; rowIndex++)
        {
            token.ThrowIfCancellationRequested();
            if (_args.Json)
                await output.WriteUtf8Async((rowIndex == 0 ? "{\n" : ",{\n").AsMemory()).ConfigureAwait(false);
            for (var column = 0; column < visible && output.IsOpen; column++)
            {
                var index = order[column];
                var text = rowIndex < 0
                    ? index < names.Length ? names[index].AsMemory() : default
                    : Field(rows[rowIndex], index);
                if (_args.Json)
                {
                    await output.WriteUtf8Async((column == 0 ? "         " : ",\n         ").AsMemory()).ConfigureAwait(false);
                    await output.WriteJsonStringAsync(names[index].AsMemory()).ConfigureAwait(false);
                    await output.WriteUtf8Async(": ".AsMemory()).ConfigureAwait(false);
                    if (text.IsEmpty)
                        await output.WriteUtf8Async("null".AsMemory()).ConfigureAwait(false);
                    else
                        await output.WriteJsonStringAsync(text).ConfigureAwait(false);
                    continue;
                }

                var padding = widths[index] - text.Length;
                var alignRight = !text.IsEmpty && (styles[index] & Style.Right) != 0;
                if (alignRight)
                    await output.WriteRepeatedByteAsync((byte)' ', padding).ConfigureAwait(false);
                await output.WriteUtf8Async(text).ConfigureAwait(false);
                if (column + 1 == visible)
                    continue;
                if (!alignRight)
                    await output.WriteRepeatedByteAsync((byte)' ', padding).ConfigureAwait(false);
                await output.WriteUtf8Async(_outputSeparator.AsMemory()).ConfigureAwait(false);
            }
            if (_args.Json)
                await output.WriteUtf8Async("\n      }".AsMemory()).ConfigureAwait(false);
            else
                await output.WriteByteAsync((byte)'\n').ConfigureAwait(false);
            await output.FlushIfFullAsync().ConfigureAwait(false);
        }
        if (_args.Json)
            await output.WriteUtf8Async("\n   ]\n}\n".AsMemory()).ConfigureAwait(false);
        await output.FlushAsync().ConfigureAwait(false);
        return !output.Result.IsError;

        static ReadOnlyMemory<char> Field(ColumnRow row, int index)
        {
            if (index >= row.Fields.Count)
                return default;
            var field = row.Fields[index];
            return row.Text.AsMemory(field.Start, field.Length);
        }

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
                var found = false;
                for (var i = 0; i < names.Length; i++)
                {
                    if (!item.SequenceEqual(names[i]))
                        continue;
                    Mark(i, style);
                    found = true;
                    break;
                }
                if (found)
                    continue;
                var dash = item.IndexOf('-');
                if (dash > 0 && TryIndex(item[..dash], out var first) && TryIndex(item[(dash + 1)..], out var last)
                    && last >= first)
                {
                    for (var i = first; i <= last; i++)
                        Mark(i, style);
                }
                else if (TryIndex(item, out var selected))
                    Mark(selected, style);
                else
                {
                    error = $"undefined column name '{item}'";
                    return false;
                }
            }
            return true;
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
