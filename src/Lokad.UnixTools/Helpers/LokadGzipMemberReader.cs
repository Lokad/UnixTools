using System.Buffers;
using GZipStream = Lokad.GZip.GZipStream;

namespace Lokad.UnixTools.Helpers;

/// <summary>Adapts the span decoder to forward-only input. The source and prefix are borrowed.</summary>
internal sealed class LokadGzipMemberReader(Stream source, ReadOnlyMemory<byte> prefix)
{
    private readonly byte[] _buffer = new byte[32 * 1024];
    private ReadOnlyMemory<byte> _pending = prefix;
    private bool _end;

    /// <summary>Retains the first bytes of the next member, even if the signature straddles reads.</summary>
    internal async ValueTask<ReadOnlyMemory<byte>> PeekSignatureAsync(CancellationToken token)
    {
        while (_pending.Length < 2 && !_end)
            await FillAsync(token).ConfigureAwait(false);
        return _pending;
    }

    /// <summary>After a zero byte, only more zeros count as padding.</summary>
    internal async ValueTask<bool> ConsumePaddingAsync(CancellationToken token)
    {
        while (!_pending.IsEmpty)
        {
            if (_pending.Span.ContainsAnyExcept((byte)0))
                return false;
            _pending = default;
            if (!_end)
                await FillAsync(token).ConfigureAwait(false);
        }
        return true;
    }

    /// <summary>Returns the decoded length after validating one complete header, payload and trailer.</summary>
    internal async Task<long> CopyMemberAsync(Stream output, Memory<byte> buffer, CancellationToken token)
    {
        using var decoder = GZipStream.CreateSpanDecoder();
        long length = 0;
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var status = decoder.Read(_pending.Span, buffer.Span, out var consumed, out var written, _end);
            _pending = _pending[consumed..];
            if (written != 0)
            {
                await output.WriteAsync(buffer[..written], token).ConfigureAwait(false);
                length += written;
            }
            switch (status)
            {
                case OperationStatus.Done:
                    return length;
                case OperationStatus.DestinationTooSmall:
                    break;
                case OperationStatus.NeedMoreData when !_end:
                    await FillAsync(token).ConfigureAwait(false);
                    break;
                default:
                    throw new InvalidDataException("Invalid or incomplete gzip member.");
            }
        }
    }

    private async ValueTask FillAsync(CancellationToken token)
    {
        var retained = _pending.Length;
        if (retained >= _buffer.Length)
            throw new InvalidDataException("The gzip decoder did not consume its input.");
        _pending.CopyTo(_buffer);
        var count = await source.ReadAsync(_buffer.AsMemory(retained), token).ConfigureAwait(false);
        _pending = _buffer.AsMemory(0, retained + count);
        _end = count == 0;
    }
}
