using ShellPipeWaitKind = Lokad.Bash.ShellPipeWaitKind;
using IShellPipeMonitor = Lokad.Bash.IShellPipeMonitor;
using System;
using System.Collections.Concurrent;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Files;

/// <summary>
/// Provides a bounded, blocking byte stream for pipe-style producer/consumer traffic.
/// </summary>
/// <remarks>
/// Threading model:
/// - Writers call <see cref="Append"/> to enqueue byte chunks. Writes block when the bounded channel is full
///   (<see cref="BoundedChannelFullMode.Wait"/>) or the byte budget is exhausted, providing pipe backpressure.
/// - ReadAsync borrows the next available chunk. Disposal commits its consumed prefix and releases
///   the corresponding byte backpressure. Read buffers may be split or left partially unconsumed.
///
/// The underlying <see cref="Channel{T}"/> accepts concurrent producers. Reads share the cursor held by this
/// buffer and must be serialized by the descriptor wrapper, as <see cref="SynchronizedFileDescriptor"/> does.
/// The channel handles producer/consumer wakeups and backpressure; the buffer additionally tracks queued bytes
/// and endpoint closure.
/// </remarks>
internal sealed class PipeBuffer
{
    // Keep byte and item bounds independent so larger transfer chunks do not penalize fragmented writers.
    private const int MaxBufferedBytes = 64 * 1024;
    private const int MaxBufferedChunks = 64;
    private const int MaxChunkBytes = MaxBufferedBytes;
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(5);
    private readonly Channel<BufferedChunk> _channel = Channel.CreateBounded<BufferedChunk>(
        new BoundedChannelOptions(MaxBufferedChunks)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = false,
            SingleWriter = false
        });
    // The lifetime registration closes the pipe itself, not only one read/write operation,
    // so execution cancellation wakes either side even if that operation used another token.
    private readonly CancellationTokenRegistration _closeOnCancellation;
    private readonly Lock _queuedBytesLock = new();

    private readonly IShellPipeMonitor? _monitor;

    private bool _writerClosed;
    private bool _readerClosed;
    private int _queuedBytes;
    private TaskCompletionSource? _queueSpaceAvailable;
    private ReadOnlyMemory<byte> _pending;
    private int _pendingOffset;
    private int _pendingReleased;
    private ByteMemoryBuilder? _lookahead;
    private ByteMemoryBuilder? _spareLookahead;
    private readonly IMemoryBudget _memoryBudget;
    private bool _pendingShared;
    private BufferedChunk? _pendingAllocation;
    private BufferedChunk? _nextAllocation;
    // Retain admitted arrays locally; returning them to a process-wide pool would lose ownership.
    private readonly ConcurrentStack<BufferedChunk> _spareChunks = new();
    private int _spareBytes;
    private readonly record struct BufferedChunk(byte[] Storage, int Length, IMemoryReservation Memory)
    {
        public ReadOnlyMemory<byte> Content => Storage.AsMemory(0, Length);
    }
    // Keep dequeued storage owned until lookahead takes it or cleanup discards it.
    private ReadOnlyMemory<byte> _nextChunk;

    public PipeBuffer(CancellationToken lifetimeToken, IShellPipeMonitor? monitor, IMemoryBudget memoryBudget)
    {
        _memoryBudget = memoryBudget;
        _monitor = monitor;
        _closeOnCancellation = lifetimeToken.Register(CloseForCancellation);

        void CloseForCancellation()
        {
            _readerClosed = true;
            _writerClosed = true;
            _channel.Writer.TryComplete();
            WakeQueueSpaceWaiters();
        }
    }

    /// <summary>
    /// Appends bytes to the pipe, blocking when the channel is full.
    /// </summary>
    /// <remarks>
    /// Returns a failure if the writer or cancellation closed the pipe, a closed result if the reader
    /// closed it, and an open result otherwise.
    /// </remarks>
    public async ValueTask<DescriptorWriteResult> WriteAsync(
        ReadOnlyMemory<byte> content,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_writerClosed)
            return DescriptorWriteResult.WriteFailure;
        if (_readerClosed)
            return DescriptorWriteResult.Closed;

        try
        {
            var offset = 0;
            if (content.IsEmpty)
                return DescriptorWriteResult.Open;

            CancellationTokenSource? timeoutCts = null;
            try
            {
                while (offset < content.Length)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var length = Math.Min(MaxChunkBytes, content.Length - offset);
                    var reserved = TryReserveQueuedBytes(length);
                    if (!reserved)
                    {
                        reserved = await ReserveQueuedBytesAsync(length, GetWriteToken()).ConfigureAwait(false);
                        StopWriteTimeout();
                        if (!reserved)
                            throw new ChannelClosedException();
                    }

                    var enqueued = false;
                    BufferedChunk? allocated = null;
                    try
                    {
                        var chunk = RentChunk(length);
                        allocated = chunk;
                        content.Span.Slice(offset, length).CopyTo(chunk.Storage);
                        enqueued = _channel.Writer.TryWrite(chunk);
                        if (!enqueued)
                        {
                            await _channel.Writer.WriteAsync(chunk, GetWriteToken()).ConfigureAwait(false);
                            StopWriteTimeout();
                            enqueued = true;
                        }
                    }
                    finally
                    {
                        if (!enqueued)
                        {
                            if (allocated is { } chunk)
                                ReturnChunk(chunk);
                            ReleaseQueuedBytes(length);
                        }
                    }

                    offset += length;
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new InvalidOperationException(
                    $"Pipe write blocked for more than {WriteTimeout.TotalSeconds:0}s.");
            }
            finally
            {
                timeoutCts?.Dispose();
            }

            BufferedChunk RentChunk(int length)
            {
                var previousCapacity = 0;
                while (_spareChunks.TryPop(out var spare))
                {
                    Interlocked.Add(ref _spareBytes, -spare.Storage.Length);
                    if (spare.Storage.Length >= length)
                        return spare with { Length = length };
                    previousCapacity = Math.Max(previousCapacity, spare.Storage.Length);
                    spare.Memory.Dispose();
                }
                var capacity = Math.Max(length, Math.Min(MaxChunkBytes, previousCapacity * 2));
                var memory = _memoryBudget.Reserve(capacity);
                try { return new BufferedChunk(new byte[capacity], length, memory); }
                catch { memory.Dispose(); throw; }
            }


            bool TryReserveQueuedBytes(int length)
            {
                lock (_queuedBytesLock)
                {
                    if (_queuedBytes > MaxBufferedBytes - length)
                        return false;

                    _queuedBytes += length;
                    return true;
                }
            }

            async ValueTask<bool> ReserveQueuedBytesAsync(int length, CancellationToken writeToken)
            {
                while (true)
                {
                    Task waitForSpace;
                    lock (_queuedBytesLock)
                    {
                        if (_readerClosed || _writerClosed)
                            return false;
                        if (_queuedBytes <= MaxBufferedBytes - length)
                        {
                            _queuedBytes += length;
                            return true;
                        }

                        _queueSpaceAvailable ??= new TaskCompletionSource(
                            TaskCreationOptions.RunContinuationsAsynchronously);
                        waitForSpace = _queueSpaceAvailable.Task;
                    }

                    await waitForSpace.WaitAsync(writeToken).ConfigureAwait(false);
                }
            }

            CancellationToken GetWriteToken()
            {
                timeoutCts ??= CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(WriteTimeout);
                return timeoutCts.Token;
            }

            void StopWriteTimeout() => timeoutCts?.CancelAfter(Timeout.InfiniteTimeSpan);
        }
        catch (ChannelClosedException)
        {
            return _readerClosed && !_writerClosed
                ? DescriptorWriteResult.Closed
                : _writerClosed ? DescriptorWriteResult.WriteFailure
                : DescriptorWriteResult.Failure(new OperationError("Pipe write failed\n"));
        }

        return DescriptorWriteResult.Open;
    }

    private DescriptorReadBufferOwner? _readBuffers;

    /// <summary>Borrows bytes, retaining lookahead until the consumer commits its prefix.</summary>
    public async ValueTask<DescriptorReadBuffer> ReadAsync(DescriptorReadRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_readerClosed)
            return DescriptorReadBuffer.Failure(ByteReadResult.ReadFailure);
        while (_pending.Length - _pendingOffset < request.MinimumBytes)
        {
            var remaining = _pending[_pendingOffset..];
            // Lookahead must let a producer finish a record larger than the pipe's queue budget.
            // These bytes remain owned by this cursor, but no longer count against the queue.
            var release = remaining.Length - _pendingReleased;
            if (release > 0)
            {
                ReleaseQueuedBytes(release);
                _pendingReleased = remaining.Length;
            }
            if (!await MoveToNextChunkAsync(this, cancellationToken).ConfigureAwait(false))
                break;
        }
        if (_readerClosed)
            return DescriptorReadBuffer.Failure(ByteReadResult.ReadFailure);
        if (_pendingOffset == _pending.Length)
            return DescriptorReadBuffer.EndOfFile;
        var length = Math.Min(request.MaximumBytes, _pending.Length - _pendingOffset);
        var final = _writerClosed && _channel.Reader.Completion.IsCompleted && _nextChunk.IsEmpty
            && _pendingOffset + length == _pending.Length;
        return (_readBuffers ??= new(ConsumePending, _memoryBudget)).Borrow(
            _pending.Slice(_pendingOffset, length), ByteReadResult.Success(length, final), canRetain: _lookahead == null);

        void ConsumePending(int length)
        {
            _pendingShared |= _readBuffers?.WasRetained == true;
            _pendingOffset += length;
            var release = Math.Max(0, length - _pendingReleased);
            _pendingReleased = Math.Max(0, _pendingReleased - length);
            if (release > 0)
                ReleaseQueuedBytes(release);
            if (_pendingOffset < _pending.Length)
                return;

            DiscardPending();
        }

        static async ValueTask<bool> MoveToNextChunkAsync(PipeBuffer buffer, CancellationToken cancellationToken)
        {
            while (true)
            {
                if (buffer._nextChunk.IsEmpty)
                {
                    var available = buffer._channel.Reader.WaitToReadAsync(cancellationToken);
                    using (available.IsCompleted ? null : buffer._monitor?.BeginRead(ShellPipeWaitKind.Read))
                    {
                        if (!await available.ConfigureAwait(false))
                            return false;
                    }
                    if (!buffer._channel.Reader.TryRead(out var next))
                        continue;
                    buffer._nextChunk = next.Content;
                    buffer._nextAllocation = next;
                }
                var chunk = buffer._nextChunk;
                var remaining = buffer._pending[buffer._pendingOffset..];
                if (remaining.IsEmpty)
                {
                    buffer.DiscardPending();
                    buffer._pending = chunk;
                    buffer._pendingAllocation = buffer._nextAllocation;
                }
                else
                {
                    if (buffer._lookahead == null || buffer._pendingOffset != 0)
                    {
                        var capacity = checked(remaining.Length + chunk.Length);
                        var replacement = buffer._spareLookahead;
                        if (replacement != null && !replacement.TryEnsureCapacity(capacity))
                            throw new MemoryBudgetExceededException();
                        replacement ??= new ByteMemoryBuilder(capacity, buffer._memoryBudget);
                        replacement.Append(remaining);
                        replacement.Append(chunk);
                        buffer._spareLookahead = null;
                        buffer.DiscardPending();
                        buffer._lookahead = replacement;
                    }
                    else
                    {
                        buffer._lookahead.Append(chunk);
                    }
                    buffer._pending = buffer._lookahead.ToMemory();
                    if (buffer._nextAllocation is { } allocation)
                        buffer.ReturnChunk(allocation);
                }
                buffer._nextChunk = default;
                buffer._nextAllocation = null;
                buffer._pendingOffset = 0;
                return true;
            }
        }
    }

    /// <summary>
    /// Marks the writer as closed and completes the channel to wake readers.
    /// </summary>
    public bool CloseWriter()
    {
        if (_writerClosed)
            return false;

        _writerClosed = true;
        var completed = _channel.Writer.TryComplete();
        WakeQueueSpaceWaiters();
        // Buffered data remains readable, so lifetime cancellation still belongs to the reader.

        return completed;
    }

    /// <summary>
    /// Marks the reader as closed and completes the channel to wake writers.
    /// </summary>
    public bool CloseReader()
    {
        try
        {
            var wasClosed = _readerClosed;
            _readerClosed = true;
            var completed = _channel.Writer.TryComplete();
            WakeQueueSpaceWaiters();
            DiscardPending();
            _spareLookahead?.Dispose();
            _spareLookahead = null;
            if (_nextAllocation is { } allocation)
                ReturnChunk(allocation);
            _nextAllocation = null;
            _nextChunk = default;
            while (_channel.Reader.TryRead(out var chunk))
                ReturnChunk(chunk);
            DiscardSpareChunks();
            return completed && !wasClosed;
        }
        finally
        {
            // The reader owns the lifetime registration, even after writer closure or cancellation.
            _closeOnCancellation.Dispose();
        }
    }

    private void DiscardPending()
    {
        if (_lookahead != null)
        {
            _lookahead.Truncate(0);
            _spareLookahead?.Dispose();
            _spareLookahead = _lookahead;
        }
        else if (!_pendingShared && _pendingAllocation is { } allocation)
            ReturnChunk(allocation);
        _pendingAllocation = null;
        _lookahead = null;
        _pending = default;
        _pendingOffset = 0;
        _pendingShared = false;
    }

    private void ReturnChunk(BufferedChunk chunk)
    {
        if (Volatile.Read(ref _readerClosed))
        {
            chunk.Memory.Dispose();
            return;
        }
        if (Interlocked.Add(ref _spareBytes, chunk.Storage.Length) > MaxBufferedBytes)
        {
            Interlocked.Add(ref _spareBytes, -chunk.Storage.Length);
            chunk.Memory.Dispose();
            return;
        }
        _spareChunks.Push(chunk);
        // A reader closing between the first check and Push must not strand admitted storage.
        if (Volatile.Read(ref _readerClosed))
            DiscardSpareChunks();
    }

    private void DiscardSpareChunks()
    {
        while (_spareChunks.TryPop(out var chunk))
        {
            Interlocked.Add(ref _spareBytes, -chunk.Storage.Length);
            chunk.Memory.Dispose();
        }
    }

    private void ReleaseQueuedBytes(int length)
    {
        TaskCompletionSource? spaceAvailable;
        lock (_queuedBytesLock)
        {
            _queuedBytes -= length;
            spaceAvailable = _queueSpaceAvailable;
            _queueSpaceAvailable = null;
        }

        spaceAvailable?.TrySetResult();
    }

    private void WakeQueueSpaceWaiters()
    {
        TaskCompletionSource? spaceAvailable;
        lock (_queuedBytesLock)
        {
            spaceAvailable = _queueSpaceAvailable;
            _queueSpaceAvailable = null;
        }

        spaceAvailable?.TrySetResult();
    }
}
