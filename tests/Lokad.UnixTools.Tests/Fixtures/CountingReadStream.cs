namespace Lokad.UnixTools.Tests;

/// <summary>Records source reads and descriptor ownership in shell integration tests.</summary>
internal sealed class CountingReadStream(byte[] bytes) : Stream
{
    private readonly MemoryStream _inner = new(bytes, writable: false);
    private readonly List<(long Offset, int Count)> _reads = [];
    public Action? BeforeRead { get; init; }
    public bool Seekable { get; init; } = true;
    public bool AllowSynchronousReads { get; init; }
    public long BytesRead { get; private set; }
    public int CloseCount { get; private set; }
    public bool WasDisposed => CloseCount != 0;
    public IReadOnlyList<(long Offset, int Count)> Reads => _reads;
    public override bool CanRead => _inner.CanRead;
    public override bool CanSeek => Seekable && _inner.CanSeek;
    public override bool CanWrite => false;
    public override long Length => _inner.Length;
    public override long Position { get => _inner.Position; set => _inner.Position = value; }
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        BeforeRead?.Invoke();
        cancellationToken.ThrowIfCancellationRequested();
        var position = Position;
        return RecordRead(position, await _inner.ReadAsync(buffer, cancellationToken));
    }
    public override int Read(byte[] buffer, int offset, int count)
    {
        if (!AllowSynchronousReads)
            throw new InvalidOperationException("File content reads must remain asynchronous.");
        BeforeRead?.Invoke();
        var position = Position;
        return RecordRead(position, _inner.Read(buffer, offset, count));
    }
    private int RecordRead(long position, int count)
    {
        BytesRead += count;
        _reads.Add((position, count));
        return count;
    }
    public override long Seek(long offset, SeekOrigin origin) => Seekable
        ? _inner.Seek(offset, origin) : throw new NotSupportedException();
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    protected override void Dispose(bool disposing)
    {
        if (disposing) { CloseCount++; _inner.Dispose(); }
        base.Dispose(disposing);
    }
}
