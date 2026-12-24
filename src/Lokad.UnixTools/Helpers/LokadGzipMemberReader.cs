using System.Buffers;
using GZipStream = Lokad.GZip.GZipStream;

namespace Lokad.UnixTools.Helpers;

/// <summary>Adapts the span decoder to forward-only input. The source is borrowed.</summary>
internal sealed class LokadGzipMemberReader(Stream source) : IDisposable
{
    private readonly byte[] _buffer = new byte[32 * 1024];
    private ReadOnlyMemory<byte> _pending;
    private GZipStream? _decoder;
    private bool _end;

    /// <summary>Retains the first bytes of the next member, even if the signature straddles reads.</summary>
    internal async ValueTask<ReadOnlyMemory<byte>> PeekAsync(int minimum, CancellationToken token)
    {
        while (_pending.Length < minimum && !_end)
            await FillAsync(token).ConfigureAwait(false);
        return _pending;
    }

    // A listing may continue after a rejected member, but not after the
    // decoder needed more input and reached EOF.
    internal bool RejectedMember { get; private set; }

    public void Dispose() => _decoder?.Dispose();

    // Validate exactly the inspected header before opening a file. Keep the
    // decoder positioned at the payload even across long comment fields.
    internal bool TryConsumeHeader(int count)
    {
        _decoder ??= GZipStream.CreateSpanDecoder();
        var status = _decoder.Read(_pending.Span[..count], stackalloc byte[1], out var consumed, out _, false);
        _pending = _pending[consumed..];
        return status == OperationStatus.NeedMoreData && consumed == count;
    }

    internal async Task<long> CopyRemainingAsync(Stream output, CancellationToken token)
    {
        long length = 0;
        while (!_pending.IsEmpty)
        {
            await output.WriteAsync(_pending, token).ConfigureAwait(false);
            length += _pending.Length;
            _pending = default;
            if (!_end)
                await FillAsync(token).ConfigureAwait(false);
        }
        return length;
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
        using var decoder = _decoder ?? GZipStream.CreateSpanDecoder();
        _decoder = null;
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
                    RejectedMember = !_end;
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
