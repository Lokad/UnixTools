using System;
using System.Buffers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Helpers;

namespace Lokad.UnixTools.Tools;

/// <summary>Renders original line bytes while tracking display columns for tabs and truncation.</summary>
internal sealed class DiffTextWriter(ShellOutputBuffer output, int maxWidth, bool expandTabs, int tabSize, CancellationToken cancellationToken)
{
    internal readonly record struct ColumnSlice(ReadOnlyMemory<byte> Content, int Width, bool Rewritten);

    internal ValueTask<ColumnSlice> WriteColumnAsync(ReadOnlyMemory<byte> content, int start) =>
        WriteColumnAsync(content, start, default);

    internal async ValueTask PadAsync(int position, int target)
    {
        if (!expandTabs && target / tabSize > position / tabSize)
        {
            await output.WriteRepeatedByteAsync((byte)'\t', target / tabSize - position / tabSize).ConfigureAwait(false);
            position = target / tabSize * tabSize;
        }
        await output.WriteRepeatedByteAsync((byte)' ', target - position).ConfigureAwait(false);
    }

    internal async ValueTask<ColumnSlice> WriteColumnAsync(ReadOnlyMemory<byte> content, int start,
        ReadOnlyMemory<byte> prefix)
    {
        var pending = 0;
        var consumed = 0;
        var width = 0;
        while (output.IsOpen && consumed < content.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var value = content.Span[consumed];
            var length = 1;
            var advance = value switch
            {
                (byte)'\t' => tabSize - width % tabSize,
                (byte)'\r' => -width,
                (byte)'\b' => width > 0 ? -1 : 0,
                < 32 or 127 => 0,
                _ => 1
            };
            if (value >= 0x80)
            {
                if (Rune.DecodeFromUtf8(content.Span[consumed..], out var rune, out length) == OperationStatus.Done)
                    advance = TextDisplayWidth.GetWidth(rune);
                else
                    length = 1;
            }
            if (advance > maxWidth - width)
                break;

            if (value == (byte)'\r' || value == (byte)'\t' && expandTabs)
            {
                await output.WriteAsync(content[pending..consumed]).ConfigureAwait(false);
                if (value == (byte)'\r')
                {
                    await output.WriteByteAsync(value).ConfigureAwait(false);
                    await PadAsync(0, start).ConfigureAwait(false);
                    if (consumed + 1 < content.Length && !prefix.IsEmpty)
                        await output.WriteAsync(prefix).ConfigureAwait(false);
                }
                else
                    await output.WriteRepeatedByteAsync((byte)' ', advance).ConfigureAwait(false);
                pending = consumed + 1;
            }
            consumed += length;
            width += advance;
        }
        await output.WriteAsync(content[pending..consumed]).ConfigureAwait(false);
        return new ColumnSlice(content[..consumed], width, Rewritten: pending > 0);
    }
}
