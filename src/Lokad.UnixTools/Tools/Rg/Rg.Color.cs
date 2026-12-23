namespace Lokad.UnixTools.Tools.Rg;

public sealed partial class Rg
{
    private static readonly ReadOnlyMemory<byte> ResetColor = "\e[0m"u8.ToArray();
    private static readonly ReadOnlyMemory<byte> FileColor = "\e[0m\e[35m"u8.ToArray();
    private static readonly ReadOnlyMemory<byte> LineNumberColor = "\e[0m\e[32m"u8.ToArray();
    private static readonly ReadOnlyMemory<byte> MatchColor = "\e[0m\e[1m\e[31m"u8.ToArray();

    internal static (int First, int Count) HighlightRange(int first, int count, int? selected) =>
        selected is { } index ? (index, 1) : (first, count);

    // All coordinates refer to undecorated output bytes. Apply escapes only
    // after computing offsets, preview boundaries and any replacement lengths.
    private async ValueTask WriteColoredAsync(ShellOutputBuffer output, LineInfo line,
        ReadOnlyMemory<byte> content, int trimmed, CancellationToken token)
    {
        var length = content.Length;
        if (length > 0 && content.Span[^1] == Terminator)
        {
            length--;
            if (_args.Crlf && length > 0 && content.Span[length - 1] == '\r')
                length--;
        }
        var written = 0;
        var colored = false;
        if (line.Counts is { } ranges)
        {
            var start = ranges.Offset + trimmed;
            var (first, count) = HighlightRange(ranges.First, ranges.Count, line.HighlightIndex);
            for (var index = first; index < first + count && output.IsOpen; index++)
            {
                token.ThrowIfCancellationRequested();
                var span = ranges.Spans[index];
                var left = Math.Max(written, span.Start - start);
                if (left >= length)
                    break;
                var end = Math.Min(length, span.Start + span.Length - start);
                if (end > left)
                    await HighlightAsync(left, end).ConfigureAwait(false);
            }
        }
        else if (length != 0)
            await HighlightAsync(0, length).ConfigureAwait(false);

        if (colored)
            await output.WriteAsync(ResetColor).ConfigureAwait(false);
        await output.WriteAsync(content[written..]).ConfigureAwait(false);

        async ValueTask HighlightAsync(int left, int end)
        {
            if (left != written)
            {
                if (colored)
                    await output.WriteAsync(ResetColor).ConfigureAwait(false);
                await output.WriteAsync(content[written..left]).ConfigureAwait(false);
                colored = false;
            }
            if (!colored)
                await output.WriteAsync(MatchColor).ConfigureAwait(false);
            await output.WriteAsync(content[left..end]).ConfigureAwait(false);
            written = end;
            colored = true;
        }
    }
}
