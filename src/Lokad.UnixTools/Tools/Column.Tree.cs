using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tools;

public sealed partial class Column
{
    private sealed record TreeCell(int Index, ReadOnlyMemory<char> Value, int Width, int Depth);
    private enum Visit : byte { Unseen, Active, Done }

    private struct TreeNode
    {
        public int Parent;
        public int FirstChild;
        public int Next;
        public Visit Visit;
    }

    private static IReadOnlyList<ColumnRow> ArrangeTree(IReadOnlyList<ColumnRow> rows, int id, int parent, int tree,
        bool decorate, List<int> widths, MemoryCapacity memory, CancellationToken token)
    {
        // Charge the index, links, ordered row references, branch records and
        // reusable indentation before allocating. Never recurse on input depth.
        var count = rows.Count;
        if (count > (int.MaxValue - 9) / 6)
            throw new MemoryBudgetExceededException();
        memory.Grow(512L + 224L * count);
        var ids = new Dictionary<string, (int Last, int Previous)>(count, StringComparer.Ordinal);
        var lookup = ids.GetAlternateLookup<ReadOnlySpan<char>>();
        var nodes = new TreeNode[count];
        for (var index = 0; index < count; index++)
        {
            token.ThrowIfCancellationRequested();
            nodes[index] = new TreeNode { Parent = -1, FirstChild = -1, Next = -1 };
            if (id >= rows[index].Fields.Count)
                continue;
            var key = Field(rows[index], id).Span;
            var previous = lookup.TryGetValue(key, out var found) ? found.Last : -1;
            if (previous < 0)
                memory.Grow(32 + 2L * key.Length);
            lookup[key] = (index, previous);
        }
        for (var index = 0; index < count; index++)
        {
            token.ThrowIfCancellationRequested();
            if (parent < rows[index].Fields.Count && lookup.TryGetValue(Field(rows[index], parent).Span, out var found))
                nodes[index].Parent = found.Last == index ? found.Previous : found.Last;
        }

        // Match parent processing in input order. The last parent that
        // would close a cycle cannot acquire that child. Keep it as a root.
        for (var index = 0; index < count; index++)
        {
            var current = index;
            while (current >= 0 && nodes[current].Visit == Visit.Unseen)
            {
                token.ThrowIfCancellationRequested();
                nodes[current].Visit = Visit.Active;
                current = nodes[current].Parent;
            }
            var cut = -1;
            if (current >= 0 && nodes[current].Visit == Visit.Active)
            {
                cut = current;
                for (var item = nodes[current].Parent; item != current; item = nodes[item].Parent)
                {
                    token.ThrowIfCancellationRequested();
                    if (nodes[item].Parent > nodes[cut].Parent)
                        cut = item;
                }
            }
            current = index;
            while (current >= 0 && nodes[current].Visit == Visit.Active)
            {
                token.ThrowIfCancellationRequested();
                nodes[current].Visit = Visit.Done;
                current = nodes[current].Parent;
            }
            if (cut >= 0)
                nodes[cut].Parent = -1;
        }

        // Prepend in reverse order to keep sibling and root order stable.
        var root = -1;
        for (var index = count - 1; index >= 0; index--)
        {
            token.ThrowIfCancellationRequested();
            ref var node = ref nodes[index];
            ref var first = ref (node.Parent < 0 ? ref root : ref nodes[node.Parent].FirstChild);
            node.Next = first;
            first = index;
        }

        var ordered = new ColumnRow[count];
        var indent = decorate ? new char[count * 2] : [];
        var position = 0;
        var depth = 0;
        for (var current = root; current >= 0;)
        {
            token.ThrowIfCancellationRequested();
            var row = rows[current];
            var node = nodes[current];
            if (depth > 0 && decorate)
            {
                var text = Field(row, tree);
                var length = 2L * depth + text.Length;
                if (length > Array.MaxLength / 2 || row.Width(tree) > int.MaxValue - depth * 2)
                    throw new MemoryBudgetExceededException();
                memory.Grow(32 + 2L * length);
                var prefix = indent.AsSpan(0, depth * 2);
                prefix[^2] = node.Next >= 0 ? '├' : '└';
                prefix[^1] = '─';
                var value = string.Concat(prefix, text.Span);
                var width = row.Width(tree) + depth * 2;
                widths[tree] = Math.Max(widths[tree], width);
                row = row with { Branch = new TreeCell(tree, value.AsMemory(), width, depth) };
                prefix[^2] = node.Next >= 0 ? '│' : ' ';
                prefix[^1] = ' ';
            }
            else if (depth > 0)
                row = row with { Branch = new TreeCell(-1, default, 0, depth) };
            ordered[position++] = row;
            if (node.FirstChild >= 0)
            {
                current = node.FirstChild;
                depth++;
                continue;
            }
            while (nodes[current].Next < 0 && nodes[current].Parent >= 0)
            {
                token.ThrowIfCancellationRequested();
                current = nodes[current].Parent;
                depth--;
            }
            current = nodes[current].Next;
        }
        return ordered;
    }
}
