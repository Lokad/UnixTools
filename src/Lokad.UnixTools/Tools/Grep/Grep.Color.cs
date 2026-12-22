using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

public sealed partial class Grep
{
    private static readonly ReadOnlyMemory<byte> MatchStart = "\e[01;31m\e[K"u8.ToArray();
    private static readonly ReadOnlyMemory<byte> FileStart = "\e[35m\e[K"u8.ToArray();
    private static readonly ReadOnlyMemory<byte> SeparatorStart = "\e[36m\e[K"u8.ToArray();
    private static readonly ReadOnlyMemory<byte> NumberStart = "\e[32m\e[K"u8.ToArray();
    private static readonly ReadOnlyMemory<byte> ColorEnd = "\e[m\e[K"u8.ToArray();
    // Name, two numbers, three separators and the match itself.
    private static readonly int MaxColorOverhead = 7 * (MatchStart.Length + ColorEnd.Length);

    private static ReadOnlyMemory<byte> ColoredFileName(ReadOnlyMemory<byte> name, byte end) =>
        end == ':' ? (byte[])[..FileStart.Span, ..name.Span, ..ColorEnd.Span, ..SeparatorStart.Span, end, ..ColorEnd.Span]
            : (byte[])[..FileStart.Span, ..name.Span, ..ColorEnd.Span, end];

    private void AppendMatch(ByteMemoryBuilder output, ReadOnlyMemory<byte> match)
    {
        if (_args.ForceColor)
            output.Append(MatchStart).Append(match).Append(ColorEnd);
        else
            output.Append(match);
    }

    private ReadOnlyMemory<byte> Highlight(ReadOnlyMemory<byte> line, PatternSet.OnlyMatchCursor cursor,
        ByteMemoryBuilder output, CancellationToken token)
    {
        var offset = 0;
        output.Truncate(0);
        while (cursor.TryGetNext(out var match))
        {
            token.ThrowIfCancellationRequested();
            if (match.IsEmpty)
                continue;
            if (!line.Span.Overlaps(match.Span, out var start) || start < offset || start > line.Length - match.Length)
                throw new UnixSearchRegexException("grep --color requires ordered matches sliced from the input record");
            output.Append(line[offset..start]);
            AppendMatch(output, match);
            offset = start + match.Length;
        }
        return offset == 0 ? line : output.Append(line[offset..]).ToMemory();
    }
}
