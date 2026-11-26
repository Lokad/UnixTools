using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Lokad.UnixTools.Tools;

/// <summary>Lets the host pull borrowed byte chunks without retaining the whole output.</summary>
internal sealed class ShellChunkReadStream(IAsyncEnumerator<ReadOnlyMemory<byte>> chunks) : Stream
{
    private ReadOnlyMemory<byte> _pending;

    /// <summary>Whether the consumer attempted a read or copy, including one that failed.</summary>
    public bool ReadStarted { get; private set; }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        ReadStarted = true;
        cancellationToken.ThrowIfCancellationRequested();
        if (buffer.IsEmpty || !await ReadNextChunkAsync(cancellationToken).ConfigureAwait(false))
            return 0;

        var length = Math.Min(_pending.Length, buffer.Length);
        _pending.Span[..length].CopyTo(buffer.Span);
        _pending = _pending[length..];
        return length;
    }

    /// <summary>Copies borrowed batches directly, preserving large writes to the store.</summary>
    public override async Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
    {
        ReadStarted = true;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bufferSize);
        while (await ReadNextChunkAsync(cancellationToken).ConfigureAwait(false))
        {
            await destination.WriteAsync(_pending, cancellationToken).ConfigureAwait(false);
            _pending = ReadOnlyMemory<byte>.Empty;
        }
    }

    private async ValueTask<bool> ReadNextChunkAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        while (_pending.IsEmpty)
        {
            if (!await chunks.MoveNextAsync().ConfigureAwait(false))
                return false;
            _pending = chunks.Current;
        }
        return true;
    }

    public override async ValueTask DisposeAsync()
    {
        await chunks.DisposeAsync().ConfigureAwait(false);
        await base.DisposeAsync().ConfigureAwait(false);
    }
}
