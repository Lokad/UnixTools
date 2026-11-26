using System;
using Lokad.UnixTools.Hosting;
using System.Numerics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Files;

/// <summary>Owns reusable byte buffering over a borrowed stream; the caller owns serialization and close.</summary>
internal sealed class StreamDescriptorReader(Stream stream, int bufferSize, IMemoryBudget memoryBudget) : IDisposable
{
    private const int MinimumBufferBytes = 16;
    private readonly IMemoryReservation _memory = memoryBudget.Reserve(0);
    private byte[]? _buffer;
    private ReadOnlyMemory<byte> _available;
    private bool _reachedEof;
    private bool _disposed;
    private DescriptorReadBufferOwner? _readBuffers;
    private long _position;
    // Positional I/O may move the physical stream. Keep sequential refill state separately;
    // outstanding lookahead stays valid and its consumption never depends on that movement.
    private long? _sequentialPosition;

    public async ValueTask<DescriptorReadBuffer> ReadAsync(DescriptorReadRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);
        while (_available.Length < request.MinimumBytes && !_reachedEof)
        {
            var capacity = Math.Min(request.MaximumBytes, Math.Max(request.MinimumBytes, bufferSize));
            if (_buffer == null || _buffer.Length < capacity)
            {
                if (capacity > ByteMemoryBuilder.MaxMemoryBuilderBytes)
                    throw new ByteMemoryBuilder.LimitExceededException();
                // Reserve geometric growth and overlap before allocating the replacement.
                var rounded = (int)Math.Min(ByteMemoryBuilder.MaxMemoryBuilderBytes,
                    BitOperations.RoundUpToPowerOf2((uint)Math.Max(MinimumBufferBytes, capacity)));
                var previousBytes = _memory.Bytes;
                _memory.Grow(rounded);
                // Own the array directly: a shared pool could retain it after its charge is released.
                try { _buffer = new byte[rounded]; }
                catch { _memory.Resize(previousBytes); throw; }
                _available.CopyTo(_buffer);
                _available = _buffer.AsMemory(0, _available.Length);
                _memory.Resize(_buffer.Length);
            }
            else
            {
                _available.CopyTo(_buffer);
                _available = _buffer.AsMemory(0, _available.Length);
            }
            // Refill only unused storage: a failing stream is allowed to overwrite its destination.
            var available = _available.Length;
            var length = Math.Min(bufferSize, Math.Min(request.MaximumBytes, _buffer.Length) - available);
            if (_sequentialPosition is { } position)
            {
                if (position >= stream.Length)
                {
                    _reachedEof = true;
                    break;
                }
                if (StreamSeeking.SeekTo(stream, position) is { } error)
                    throw new ShellDescriptorReadException(error);
            }
            var count = await stream.ReadAsync(_buffer.AsMemory(available, length), cancellationToken)
                .ConfigureAwait(false);
            if (_sequentialPosition.HasValue)
                _sequentialPosition += count;
            _available = _buffer.AsMemory(0, available + count);
            _reachedEof = count == 0;
        }
        if (_available.IsEmpty)
            return DescriptorReadBuffer.EndOfFile;
        var offered = Math.Min(request.MaximumBytes, _available.Length);
        return (_readBuffers ??= new(count =>
        {
            _available = _available[count..];
            _position += count;
        }, memoryBudget)).Borrow(
            _available[..offered], ByteReadResult.Success(offered, _reachedEof && offered == _available.Length), canRetain: false);
    }

    /// <summary>Reads a private forward cursor, reusing lookahead and skipping uncached bytes when possible.</summary>
    /// <remarks>The owner releases all borrows before advancing. Skipping invalidates this reader's continuations.</remarks>
    internal async ValueTask<DescriptorReadBuffer> ReadForwardAsync(
        long offset, DescriptorReadRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (offset < _position)
            throw new ArgumentOutOfRangeException(nameof(offset), "Content cursors cannot move backward.");
        if (offset - _position > _available.Length && stream.CanSeek)
        {
            // Save the refill position before a physical seek that may move and then fail.
            _sequentialPosition ??= stream.Position;
            if (StreamSeeking.SeekTo(stream, offset) is { } error)
                throw new ShellDescriptorReadException(error);
            _sequentialPosition = offset;
            _position = offset;
            _available = ReadOnlyMemory<byte>.Empty;
            _reachedEof = false;
            _readBuffers = null;
        }
        while (_position < offset)
        {
            using var skipped = await ReadAsync(
                DescriptorReadRequest.UpTo((int)Math.Min(bufferSize, offset - _position)), cancellationToken)
                .ConfigureAwait(false);
            skipped.Result.ThrowIfError();
            if (skipped.Content.IsEmpty)
                throw new IOException("File content ended before the selected read offset.");
            skipped.Consume(skipped.Content.Length);
        }
        return await ReadAsync(request, cancellationToken).ConfigureAwait(false);
    }

    internal DescriptorReadInfo GetReadInfo()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return stream.CanSeek ? DescriptorReadInfo.RandomAccess(stream.Length) : default;
    }

    internal async ValueTask<DescriptorReadAtResult> ReadAtAsync(long offset, Memory<byte> destination, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        if (destination.IsEmpty)
            throw new ArgumentException("Destination must not be empty.", nameof(destination));
        cancellationToken.ThrowIfCancellationRequested();
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!stream.CanSeek)
            return default;
        var length = stream.Length;
        if (offset >= length)
            return DescriptorReadAtResult.FromRead(ByteReadResult.EndOfFile);
        // Save before any movement, including a seek or read that throws after moving.
        _sequentialPosition ??= stream.Position;
        if (StreamSeeking.SeekTo(stream, offset) is { } error)
            return DescriptorReadAtResult.Failure(error);
        var count = await stream.ReadAsync(destination[..(int)Math.Min(destination.Length, length - offset)], cancellationToken)
            .ConfigureAwait(false);
        return DescriptorReadAtResult.FromRead(count == 0 ? ByteReadResult.EndOfFile
            : ByteReadResult.Success(count, offset + count == length));
    }

    /// <summary>Discards owned buffering after the descriptor has released all borrows.</summary>
    public void Dispose()
    {
        _disposed = true;
        _available = ReadOnlyMemory<byte>.Empty;
        _buffer = null;
        _memory.Dispose();
    }
}
