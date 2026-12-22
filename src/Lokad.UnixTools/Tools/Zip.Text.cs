using System.IO.Compression;

namespace Lokad.UnixTools.Tools;

public sealed partial class Zip
{
    private enum LineConversion { None, ToCrlf, FromCrlf }

    // One admitted 64 KiB buffer is shared across members. Progress counts input bytes.
    private async Task<bool> CopyPayloadAsync(Stream input, Stream target, CompressionLevel level,
        byte[] buffer, ShellDiagnosticWriter? dots, CancellationToken ct)
    {
        const int interval = 10 * 1024 * 1024;
        var pending = 0;
        var printed = false;
        var conversion = _conversion;
        var carried = 0;
        var first = true;
        var block = level == CompressionLevel.NoCompression ? 16384 : buffer.Length;
        var sample = conversion == LineConversion.ToCrlf ? block / 2 : block - 1;
        while (true)
        {
            // Info-ZIP samples one compressor block, reserving room for expansion or lookahead.
            // Fill it across short host reads so the same bytes always classify the same way.
            int count;
            if (first && conversion != LineConversion.None)
                count = await input.ReadAtLeastAsync(buffer.AsMemory(0, sample), sample,
                    throwOnEndOfStream: false, ct).ConfigureAwait(false);
            else
            {
                var capacity = conversion == LineConversion.ToCrlf ? buffer.Length / 2 : buffer.Length;
                count = await input.ReadAsync(buffer.AsMemory(carried, capacity - carried), ct).ConfigureAwait(false);
            }
            if (count == 0)
                break; // A final CR or DOS EOF byte is dropped in -ll mode.
            if (first && conversion != LineConversion.None && !IsText(buffer.AsSpan(0, count)))
                conversion = LineConversion.None;
            first = false;

            var end = count + carried;
            var length = end;
            carried = 0;
            if (conversion == LineConversion.ToCrlf)
                length = ExpandNewlines(buffer, length);
            else if (conversion == LineConversion.FromCrlf)
            {
                if (buffer[length - 1] is 13 or 26)
                    carried = 1;
                length = CollapseNewlines(buffer.AsSpan(0, length - carried));
            }
            if (length != 0)
                await target.WriteAsync(buffer.AsMemory(0, length), ct).ConfigureAwait(false);
            if (carried != 0)
                buffer[0] = buffer[end - 1];

            if (dots?.Result.CanAcceptMore == true && (pending += count) >= interval)
            {
                pending -= interval;
                if ((await dots.WriteAsync(".", ct).ConfigureAwait(false)).IsError)
                    return false;
                printed = true;
            }
        }
        if (printed && dots != null)
            await dots.WriteAsync("\n", ct).ConfigureAwait(false);
        return true;
    }

    private static bool IsText(ReadOnlySpan<byte> sample)
    {
        var printable = false;
        foreach (var value in sample)
        {
            if (value >= 32)
                printable = true;
            else if (value is not (>= 7 and <= 13 or 26 or 27))
                return false;
        }
        return printable;
    }

    private static int ExpandNewlines(Span<byte> buffer, int length)
    {
        var size = length + buffer[..length].Count((byte)'\n');
        var write = size;
        for (var read = length - 1; read >= 0; read--)
        {
            var value = buffer[read];
            buffer[--write] = value;
            if (value == '\n')
                buffer[--write] = (byte)'\r';
        }
        return size;
    }

    private static int CollapseNewlines(Span<byte> buffer)
    {
        var write = 0;
        for (var read = 0; read < buffer.Length; read++)
        {
            if (buffer[read] == '\r' && read + 1 < buffer.Length && buffer[read + 1] == '\n')
                read++;
            buffer[write++] = buffer[read];
        }
        return write;
    }
}
