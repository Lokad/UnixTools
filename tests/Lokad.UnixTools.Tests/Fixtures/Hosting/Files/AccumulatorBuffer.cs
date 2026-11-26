using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Files;

/// <summary>
/// Accumulates appended bytes up to a fixed limit until the writer is closed.
/// </summary>
/// <remarks>
/// Writers may append until <see cref="CloseWriter"/> is called. Reads are rejected before writer closure,
/// which allows successful reads to expose slices over the stable backing buffer without copying data.
/// Closing both endpoints discards private storage. Published snapshots stay charged to the enclosing owner.
/// </remarks>
internal sealed class AccumulatorBuffer
{
    private const int InitialCapacity = 256;
    private readonly Lock _lock = new();
    private readonly int _maxBufferedBytes;
    private readonly IMemoryBudget _memoryBudget;
    private readonly IMemoryScope _storageMemory;
    private byte[] _buffer;
    private int _length;
    private int _readOffset;
    private bool _writerClosed;
    private bool _readerClosed;
    private bool _contentRetained;
    private bool _isTruncated;

    public AccumulatorBuffer(int maxBufferedBytes, IMemoryBudget memoryBudget)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxBufferedBytes);
        _maxBufferedBytes = maxBufferedBytes;
        _memoryBudget = memoryBudget;
        _storageMemory = memoryBudget.CreateScope();
        try { _buffer = ScopedMemory.Allocate(Math.Min(InitialCapacity, maxBufferedBytes), _storageMemory); }
        catch { _storageMemory.Dispose(); throw; }
    }

    /// <summary>Whether an append discarded bytes after reaching the capture limit.</summary>
    public bool IsTruncated
    {
        get { lock (_lock) return _isTruncated; }
    }

    /// <summary>Publishes the accumulated content, retaining its allowance until the enclosing owner ends.</summary>
    public ReadOnlyMemory<byte> Content
    {
        get
        {
            lock (_lock)
            {
                _contentRetained = true;
                return _buffer.AsMemory(0, _length);
            }
        }
    }

    /// <summary>
    /// Appends bytes to the buffer, truncating if the max buffered size would be exceeded.
    /// </summary>
    public ValueTask<DescriptorWriteResult> WriteAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        lock (_lock)
        {
            if (content.IsEmpty)
                return ValueTask.FromResult(DescriptorWriteResult.Open);

            if (_writerClosed)
                return ValueTask.FromResult(DescriptorWriteResult.WriteFailure);

            var available = _maxBufferedBytes - _length;
            _isTruncated |= content.Length > available;
            if (available <= 0)
                return ValueTask.FromResult(DescriptorWriteResult.Open);

            var wroteBytes = Math.Min(available, content.Length);
            var capacity = _length + wroteBytes;
            if (capacity > _buffer.Length)
            {
                // Use wide arithmetic so doubling cannot overflow for large capture limits.
                var newSize = (int)Math.Min(_maxBufferedBytes, Math.Max(capacity, 2L * _buffer.Length));
                var replacement = ScopedMemory.Allocate(newSize, _storageMemory);
                _buffer.AsSpan(0, _length).CopyTo(replacement);
                _buffer = replacement;
            }
            content.Span[..wroteBytes].CopyTo(_buffer.AsSpan(_length));
            _length += wroteBytes;
        }

        return ValueTask.FromResult(DescriptorWriteResult.Open);
    }

    private DescriptorReadBufferOwner? _readBuffers;

    /// <summary>Borrows captured bytes after the writer has closed.</summary>
    public ValueTask<DescriptorReadBuffer> ReadAsync(DescriptorReadRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (!_writerClosed)
                throw new InvalidOperationException("Cannot read accumulator content before the writer has closed.");
            if (_readOffset >= _length)
                return ValueTask.FromResult(DescriptorReadBuffer.EndOfFile);
            var length = Math.Min(request.MaximumBytes, _length - _readOffset);
            return ValueTask.FromResult((_readBuffers ??= new(Consume, _memoryBudget)).Borrow(_buffer.AsMemory(_readOffset, length),
                ByteReadResult.Success(length, _readOffset + length == _length), canRetain: true));
        }

        void Consume(int count)
        {
            lock (_lock)
            {
                _contentRetained |= _readBuffers?.WasRetained == true;
                _readOffset += count;
            }
        }
    }

    /// <summary> Marks the writer as closed. Returns true if not already closed. </summary>
    public bool CloseWriter()
    {
        lock (_lock)
        {
            var wasClosed = _writerClosed;
            _writerClosed = true;
            ReleaseClosedStorage();
            return !wasClosed;
        }
    }

    /// <summary>Closes the reader after its final borrow has been released.</summary>
    public void CloseReader()
    {
        lock (_lock)
        {
            _readerClosed = true;
            ReleaseClosedStorage();
        }
    }

    private void ReleaseClosedStorage()
    {
        // Standard captures have no reader endpoint. Explicitly retained pipe snapshots
        // also keep their allowance until the enclosing owner ends, as pipeline reads do.
        if (!_readerClosed || !_writerClosed || _contentRetained)
            return;
        _buffer = [];
        _length = 0;
        _storageMemory.Dispose();
    }
}
