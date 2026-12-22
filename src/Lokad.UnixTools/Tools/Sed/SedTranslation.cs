using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tools;

internal sealed class SedTranslation
{
    private readonly Dictionary<int, ReadOnlyMemory<byte>> _map;
    private readonly UnixRegexTextMode _mode;

    private SedTranslation(Dictionary<int, ReadOnlyMemory<byte>> map, UnixRegexTextMode mode)
    {
        _map = map;
        _mode = mode;
    }

    internal static bool TryCreate(string source, string destination, UnixRegexTextMode mode,
        IMemoryBudget memory, CancellationToken token, [NotNullWhen(true)] out SedTranslation? translation)
    {
        translation = null;
        // The script scope owns both decoded byte arrays and the map through the last cycle.
        var capacity = mode == UnixRegexTextMode.Bytes ? Math.Min(256, source.Length) : source.Length;
        memory.Reserve(256L + 64L * capacity + source.Length + destination.Length);
        var from = Decode(source);
        var to = Decode(destination);
        var map = new Dictionary<int, ReadOnlyMemory<byte>>(capacity);
        while (!from.IsEmpty && !to.IsEmpty)
        {
            token.ThrowIfCancellationRequested();
            var key = Next(from.Span, mode, out var inputLength);
            Next(to.Span, mode, out var outputLength);
            // GNU sed uses a byte table in the C locale and first-match lookup in UTF-8.
            if (mode == UnixRegexTextMode.Bytes)
                map[key] = to[..outputLength];
            else
                map.TryAdd(key, to[..outputLength]);
            from = from[inputLength..];
            to = to[outputLength..];
        }
        if (!from.IsEmpty || !to.IsEmpty)
            return false;
        translation = new SedTranslation(map, mode);
        return true;

        static ReadOnlyMemory<byte> Decode(string text)
        {
            var bytes = new byte[text.Length];
            var count = 0;
            for (var index = 0; index < text.Length; index++)
            {
                if (text[index] == '\\' && index + 1 < text.Length)
                {
                    index++;
                    bytes[count++] = SedByteEscape.Decode(text, ref index);
                }
                else
                    bytes[count++] = (byte)text[index];
            }
            return bytes.AsMemory(0, count);
        }
    }

    internal ReadOnlyMemory<byte> Apply(ReadOnlyMemory<byte> input, MemoryCapacity memory, CancellationToken token)
    {
        ByteMemoryBuilder? output = null;
        try
        {
            var copied = 0;
            for (var offset = 0; offset < input.Length;)
            {
                token.ThrowIfCancellationRequested();
                var key = Next(input.Span[offset..], _mode, out var length);
                if (_map.TryGetValue(key, out var replacement))
                {
                    output ??= new ByteMemoryBuilder(Math.Min(input.Length, 4096), memory);
                    output.Append(input.Span[copied..offset]).Append(replacement);
                    copied = offset + length;
                }
                offset += length;
            }
            if (output == null)
                return input;
            output.Append(input.Span[copied..]);
            return output.DetachSnapshot();
        }
        finally
        {
            output?.Dispose();
        }
    }

    private static int Next(ReadOnlySpan<byte> bytes, UnixRegexTextMode mode, out int length)
    {
        if (mode == UnixRegexTextMode.Utf8 && bytes[0] >= 128)
        {
            if (Rune.DecodeFromUtf8(bytes, out var rune, out length) == OperationStatus.Done)
                return rune.Value;
            // Each malformed byte has a distinct key outside the Unicode range.
            length = 1;
            return ~bytes[0];
        }
        length = 1;
        return bytes[0];
    }
}
