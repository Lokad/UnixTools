using System.IO.Compression;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Helpers;

/// <summary>
/// Validates gzip member completion when read through EOF. Borrows the compressed
/// source. A consumer that stops early never drains or validates the unread suffix.
/// </summary>
internal sealed class GzipReadStream : Stream
{
    private readonly GZipStream _decoder;
    private bool _probed;

    public GzipReadStream(Stream source) : this(source, default) { }

    // The caller keeps a previously inspected header prefix stable until read.
    internal GzipReadStream(Stream source, ReadOnlyMemory<byte> prefix)
    {
        // GZipStream accepts physical EOF even inside a header, DEFLATE block or trailer.
        // On both supported runtimes it probes for the next member *after* verifying
        // CRC and length. Give it one non-magic byte in a separate read at EOF.
        // A complete stream stops there. A truncated stream either fails validation,
        // consumes the probe as data, or tries to read again. Never emit probe output.
        var guarded = new HostDescriptorReadStream(ReadCompressedAsync, CancellationToken.None);
        _decoder = new GZipStream(guarded, CompressionMode.Decompress);

        async ValueTask<ByteReadResult> ReadCompressedAsync(Memory<byte> buffer, CancellationToken token)
        {
            if (!prefix.IsEmpty)
            {
                var length = Math.Min(prefix.Length, buffer.Length);
                prefix[..length].CopyTo(buffer);
                prefix = prefix[length..];
                return ByteReadResult.Success(length, reachedEoF: false);
            }
            if (_probed)
                throw new InvalidDataException("Truncated gzip member.");
            var count = await source.ReadAsync(buffer, token).ConfigureAwait(false);
            if (count > 0)
                return ByteReadResult.Success(count, reachedEoF: false);
            _probed = true;
            buffer.Span[0] = 0xff;
            return ByteReadResult.Success(1, reachedEoF: false);
        }
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (buffer.IsEmpty)
            return 0;
        var count = await _decoder.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        if (count == 0 && !_probed)
            throw new InvalidDataException("Unexpected trailing data after gzip member.");
        if (count != 0 && _probed)
            throw new InvalidDataException("Truncated gzip member.");
        return count;
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

    public override bool CanRead => _decoder.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _decoder.Dispose();
        base.Dispose(disposing);
    }
}
