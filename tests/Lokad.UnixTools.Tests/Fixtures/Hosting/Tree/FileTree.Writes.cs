using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Lokad.ContentAddr;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tree;

// Independent opens have independent cursors and output buffers. Publishing an entire buffer
// on close would let cleanup order overwrite another handle's writes, so each descriptor keeps
// a journal mapping successful writes from its buffer to the file. Aliases share one descriptor.
//
// A replacement with open writers starts a new WriteEpoch. An append captures it before buffer I/O;
// afterward, one compare-and-swap assigns its file position and ordering version together.
// I/O and close are serialized per handle; separate handles can perform I/O concurrently.
// Installed write positions never change, and independent writers never wait for each other's I/O.
//
// Tree operations and closes have one serialized owner (FileTreeAccess in BasicShellHost).
// Close overlays the descriptor's journal onto the published interval map, choosing the newer
// version at each byte. It reuses finalized content when possible, otherwise streams a merge.
// Only journaled bytes are published: if concurrent writes force late journal growth that is
// refused, the copied payload is skipped by subsequent source offsets. Close still finalizes
// every owned buffer, and a failed finalization or merge leaves published content unchanged.
//
// Journal storage grows only for a new range. Each reserved private range also reserves a slot
// for splitting a published interval; close transfers only the retained intervals' net growth
// and releases discarded history. The map's one base interval needs no extra slot. The shared
// governor covers journal arrays, output buffers, merge scratch and both interval maps.
// Enabling merges admits existing slots. New slots are admitted before writes.
// Merges stream their output into store-owned storage. Replacement prunes obsolete
// journals on their next write or close. The last close releases all ordering history.
public sealed partial class FileTree
{
    private const int RangeBytes = 4 * sizeof(long);
    private const int HistorySlotsPerRange = 2;

    // SourceOffset -1 selects already-published bytes when constructing a merge plan.
    private readonly record struct WriteRange(long Start, long End, long SourceOffset, long Version);

    // One immutable identity per replacement. In-flight I/O retains its own epoch, so a
    // replacement cannot pair an old append offset with a new write version.
    private sealed class WriteEpoch(long length)
    {
        // Bound interval fragmentation and the work needed to merge competing writers.
        private const int MaximumRangeSlots = 2 * 64 * 1024;
        private long _initialLength = length;
        private WritePosition? _position;
        private int _rangeSlots;

        // Only capacity changes share this lock. No I/O runs under it. A single
        // ordinary writer needs neither interval maps nor merge storage.
        private IMemoryReservation? _mergeMemory;

        public void SetMergeMemory(IMemoryReservation? memory)
        {
            lock (this)
            {
                memory?.Resize(MergeBytes(_rangeSlots + 1));
                _mergeMemory = memory;
            }
        }

        public bool TryReserveRangeSlots(int count)
        {
            lock (this)
            {
                var next = _rangeSlots + count;
                if (next > MaximumRangeSlots)
                    return false;
                var bytes = MergeBytes(next + 1);
                if (_mergeMemory != null && bytes > _mergeMemory.Bytes)
                    _mergeMemory.Resize(bytes);
                _rangeSlots = next;
                return true;
            }
        }

        public void ReleaseRangeSlots(int count, int publishedCapacity)
        {
            lock (this)
            {
                _rangeSlots -= count;
                // The old map and the new plan coexist until publication succeeds.
                // Coalescing can leave a retained array larger than the live intervals.
                _mergeMemory?.Resize(MergeBytes(Math.Max(publishedCapacity, _rangeSlots + 1)));
            }
        }

        private static long MergeBytes(int capacity) =>
            DescriptorReader.BufferSize + 2L * (64 + capacity * RangeBytes);

        public void Reset(long newLength)
        {
            // Only reused after the last writer closes, when no descriptor I/O can still reach it.
            _initialLength = newLength;
            _position = null;
            _rangeSlots = 0;
        }

        public WriteRange PreviewWrite(WritableFileOpenMode mode, long position, long sourceOffset, int length) =>
            GetWrite(Volatile.Read(ref _position), mode, position, sourceOffset, length);

        public bool TryRecordWrite(DeltaFileDescriptor writer, WritableFileOpenMode mode, long position,
            long sourceOffset, int length, out WriteRange write)
        {
            // Failed exchanges never publish this candidate, so retries can reuse it.
            var next = new WritePosition();
            while (true)
            {
                var previous = Volatile.Read(ref _position);
                write = GetWrite(previous, mode, position, sourceOffset, length);
                if (!writer.TryPrepareJournal(write))
                    return false;
                next.Length = Math.Max(previous?.Length ?? _initialLength, write.End);
                next.Version = write.Version;
                if (Interlocked.CompareExchange(ref _position, next, previous) == previous)
                    return true;
            }
        }

        private WriteRange GetWrite(WritePosition? current, WritableFileOpenMode mode, long position, long sourceOffset, int length)
        {
            // No state object is needed until this epoch records its first successful write.
            var start = mode == WritableFileOpenMode.WriteAppend ? current?.Length ?? _initialLength : position;
            return new WriteRange(start, checked(start + length), sourceOffset, checked((current?.Version ?? 0) + 1));
        }
    }

    private sealed class WritePosition
    {
        // Only an unpublished candidate is mutable; installed states never change.
        public long Length;
        public long Version;
    }

    private sealed partial class DeltaFile
    {
        private WriteEpoch _writeEpoch = new(0);
        private long _publicationRevision;
        private int _writerCount;
        private List<WriteRange>? _publishedRanges;
        private int PublishedSlots => (_publishedRanges?.Count ?? 1) - 1;
        private byte[]? _mergeBuffer;
        private IMemoryReservation? _mergeMemory;

        public int PublishedCapacity => _publishedRanges?.Capacity ?? 0;
        public long DetachedMetadataBytes { get; set; }
        public bool HasOpenWriters => _writerCount != 0;
        public long PublicationRevision => _publicationRevision;
        public WriteEpoch CurrentWriteEpoch => Volatile.Read(ref _writeEpoch);

        public void PrepareMergeForOpenWriters(bool openingReadWrite)
        {
            if ((_writerCount == 0 && !openingReadWrite) || _mergeBuffer != null)
                return;
            // Opens, replacements and closes share the tree owner; append loops never
            // mutate this storage. One buffer serves both merge cursors until the last close.
            var reservation = memoryBudget.Reserve(DescriptorReader.BufferSize);
            try
            {
                var buffer = new byte[DescriptorReader.BufferSize];
                _writeEpoch.SetMergeMemory(reservation);
                _mergeBuffer = buffer;
                _mergeMemory = reservation;
            }
            catch { reservation.Dispose(); throw; }
        }

        public void OpenWriter() => _writerCount++;

        public void ReleaseIdleMergeBuffer()
        {
            if (_writerCount != 0 || _mergeMemory == null)
                return;
            _writeEpoch.SetMergeMemory(null);
            _mergeBuffer = null;
            _mergeMemory.Dispose();
            _mergeMemory = null;
        }

        public void FinishWriter(FileTree tree)
        {
            if (--_writerCount == 0)
            {
                ResetWrites();
                ReleaseIdleMergeBuffer();
                tree.ReleaseDetachedMetadata(this);
            }
        }

        private void ResetWrites()
        {
            var slots = PublishedSlots;
            _publishedRanges = null;
            if (slots > 0)
                _writeEpoch.ReleaseRangeSlots(slots, 0);
            if (_writerCount == 0)
                _writeEpoch.Reset(Length);
            else
            {
                // Older journals can still close, but can no longer publish.
                _writeEpoch.SetMergeMemory(null);
                var next = new WriteEpoch(Length);
                next.SetMergeMemory(_mergeMemory);
                Volatile.Write(ref _writeEpoch, next);
            }
        }

        public async ValueTask<int> PublishAsync(DeltaFileDescriptor writer, FileContentSource final,
            FileTree tree)
        {
            if (writer.WriteCount == 0)
            {
                // Forced blob output must also publish an empty file, unless it was replaced.
                if (writer.PublishesEmptyFile && writer.InitialRevision == _publicationRevision)
                    ApplyContent(final);
                return 0;
            }
            if (writer.Epoch != _writeEpoch)
                return 0;

            var first = writer.GetWrite(0);
            var canReuseFinal = !writer.ForceBlob || final.Blob != null;
            // Preserve the ordinary single-writer path: reuse its finalized backing without
            // constructing a merge plan or committing another blob.
            if (canReuseFinal && writer.WriteCount == 1 && _publishedRanges == null
                && writer.InitialRevision == _publicationRevision
                && first.Start == first.SourceOffset && first.End == final.ContentSize && first.End >= Length)
            {
                ApplyContent(final);
                if (_writerCount > 1)
                {
                    _publishedRanges = new List<WriteRange>(2);
                    if (first.Start > 0)
                        _publishedRanges.Add(new WriteRange(0, first.Start, -1, 0));
                    _publishedRanges.Add(first);
                }
                StatusChangedAt = ModifiedAt = DateTimeOffset.UtcNow;
                return PublishedSlots;
            }

            var nextWrite = 0;
            var end = Math.Max(Length, writer.GetWrite(writer.WriteCount - 1).End);
            // Each incoming interval can add at most two boundaries. Allocate
            // once within the admitted capacity, even if no ranges coalesce.
            var plan = new List<WriteRange>((_publishedRanges?.Count ?? 1) + HistorySlotsPerRange * writer.WriteCount);
            var nextPublished = 0;
            var position = 0L;
            var changed = false;
            var reuseFinal = canReuseFinal && end == final.ContentSize;
            while (position < end)
            {
                var published = new WriteRange(0, end, -1, 0);
                if (_publishedRanges != null && position < Length)
                {
                    while (_publishedRanges[nextPublished].End <= position)
                        nextPublished++;
                    published = _publishedRanges[nextPublished];
                }
                else if (position < Length)
                    published = published with { End = Length };

                while (nextWrite < writer.WriteCount && writer.GetWrite(nextWrite).End <= position)
                    nextWrite++;
                var boundary = published.End;
                var offset = -1L;
                var version = published.Version;
                if (nextWrite < writer.WriteCount)
                {
                    var incoming = writer.GetWrite(nextWrite);
                    if (incoming.Start > position)
                        boundary = Math.Min(boundary, incoming.Start);
                    else
                    {
                        boundary = Math.Min(boundary, incoming.End);
                        if (incoming.Version > version)
                        {
                            offset = incoming.SourceOffset + position - incoming.Start;
                            version = incoming.Version;
                            changed = true;
                        }
                    }
                }
                var range = new WriteRange(position, boundary, offset, version);
                reuseFinal &= offset >= 0 ? offset == position
                    : writer.InitialRevision == _publicationRevision && boundary <= writer.InitialLength;
                if (plan.Count > 0 && plan[^1].Version == version
                    && (offset < 0 ? plan[^1].SourceOffset < 0
                        : plan[^1].SourceOffset >= 0 && plan[^1].SourceOffset + position - plan[^1].Start == offset))
                    plan[^1] = plan[^1] with { End = boundary };
                else
                    plan.Add(range);
                position = boundary;
            }
            if (!changed)
                return 0;

            var previous = GetContentSource(this);
            if (!reuseFinal && previous.Kind == FileContentSourceKind.InitialPath
                && !previous.HasInlineContent && previous.Blob == null)
            {
                previous = await tree.GetContentSourceAsync(InitialPath, this, CancellationToken.None).ConfigureAwait(false);
                if (previous.ContentSize != Length)
                    throw new IOException("File content length does not match the selected version.");
            }
            var content = reuseFinal
                ? final
                : await MergeWriteContentAsync(previous, final, plan, tree._store, tree.MemoryBudget,
                    _mergeBuffer ?? throw new InvalidOperationException("Write merges require admitted merge storage.")).ConfigureAwait(false);
            ApplyContent(content);
            var previousSlots = PublishedSlots;
            _publishedRanges = plan;
            StatusChangedAt = ModifiedAt = DateTimeOffset.UtcNow;
            return PublishedSlots - previousSlots;

            // Each source cursor advances monotonically; publication never commits per append.
            static async ValueTask<FileContentSource> MergeWriteContentAsync(FileContentSource previous,
                FileContentSource incoming, IReadOnlyList<WriteRange> ranges, IStore store,
                IMemoryBudget budget, byte[] buffer)
            {
                var oldReader = new WriteRangeReader(previous, buffer);
                var newReader = new WriteRangeReader(incoming, buffer);
                // Stream merges into store-owned storage without a second inline output buffer.
                var output = BlobFileDescriptor.CreateStreamingBlobWriter(store, budget);
                ExceptionDispatchInfo? failure = null;
                var result = FileContentSource.None;
                try
                {
                    foreach (var range in ranges)
                        await (range.SourceOffset < 0 ? oldReader : newReader).CopyToAsync(output,
                            range.SourceOffset < 0 ? range.Start : range.SourceOffset, range.End - range.Start).ConfigureAwait(false);
                    _ = await output.CloseAsync(CancellationToken.None).ConfigureAwait(false);
                    result = await output.GetFinalValue(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    failure = ExceptionDispatchInfo.Capture(exception);
                }
                await CloseAsync(oldReader.CloseAsync()).ConfigureAwait(false);
                await CloseAsync(newReader.CloseAsync()).ConfigureAwait(false);
                await CloseAsync(output.CloseAsync(CancellationToken.None)).ConfigureAwait(false);
                failure?.Throw();
                return result;

                async ValueTask CloseAsync(ValueTask<bool> close)
                {
                    try { _ = await close.ConfigureAwait(false); }
                    catch (Exception exception) { failure ??= ExceptionDispatchInfo.Capture(exception); }
                }
            }
        }
    }

    private sealed class DeltaFileDescriptor(
        DeltaFile file, IFileDescriptor descriptor, FileTree tree, WritableFileOpenMode mode,
        FileContentSource source, bool forceBlob) : IFileDescriptor
    {
        private FileDescriptorState _state;
        private long _position;
        private long _sourceOffset = mode == WritableFileOpenMode.ReadWrite ? 0 : source.ContentSize;
        private FileContentReader? _reader;
        private DescriptorReadBuffer _borrowedRead;
        private DescriptorReadBufferOwner? _readBuffers;
        private FileContentSource _finalReadWriteContent;
        private WriteRange _lastWrite;
        private List<WriteRange>? _writes;
        private int _reservedRanges;
        private IMemoryReservation? _journalMemory;

        public long InitialRevision { get; } = file.PublicationRevision;
        // Only append buffers retain the original prefix; read/write buffers contain new payloads only.
        public long InitialLength { get; } = mode == WritableFileOpenMode.ReadWrite ? 0 : source.ContentSize;
        public bool ForceBlob => forceBlob;
        public bool PublishesEmptyFile => forceBlob && mode == WritableFileOpenMode.WriteTruncate;
        public WriteEpoch Epoch { get; private set; } = file.CurrentWriteEpoch;
        public int WriteCount => _writes?.Count ?? (_lastWrite.End > _lastWrite.Start ? 1 : 0);
        public WriteRange GetWrite(int index) => _writes == null ? _lastWrite : _writes[index];

        public async ValueTask<DescriptorWriteResult> WriteAsync(ReadOnlyMemory<byte> content,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_state.IsClosed)
                return DescriptorWriteResult.WriteFailure;

            if (content.IsEmpty)
                return await descriptor.WriteAsync(content, cancellationToken).ConfigureAwait(false);

            var epoch = file.CurrentWriteEpoch;
            if (Epoch != epoch)
            {
                ReleaseJournal(transferredSlots: 0);
                Epoch = epoch;
            }
            if (!TryPrepareJournal(epoch.PreviewWrite(mode, _position, _sourceOffset, content.Length)))
                return HistoryLimitFailure();
            var result = await descriptor.WriteAsync(content, cancellationToken).ConfigureAwait(false);
            if (!result.CanAcceptMore)
                return result;

            // Buffered bytes advance this cursor even if a concurrent write forces refused growth.
            // Such bytes remain unjournaled, so neither close nor a later append can publish them.
            var sourceOffset = _sourceOffset;
            _sourceOffset = checked(sourceOffset + content.Length);
            if (!epoch.TryRecordWrite(this, mode, _position, sourceOffset, content.Length, out var write))
                return HistoryLimitFailure();
            if (CanCoalesce(write))
            {
                _lastWrite = _lastWrite with { End = write.End, Version = write.Version };
                if (_writes != null)
                    _writes[^1] = _lastWrite;
            }
            else
            {
                _writes?.Add(write);
                _lastWrite = write;
            }
            _position = write.End;
            _readBuffers?.AdvancePosition(content.Length);
            return result;

            static DescriptorWriteResult HistoryLimitFailure() =>
                DescriptorWriteResult.Failure(new OperationError("File write history limit exceeded.\n"));
        }

        private bool CanCoalesce(WriteRange write) => WriteCount > 0 && _lastWrite.End == write.Start
            && _lastWrite.SourceOffset + _lastWrite.End - _lastWrite.Start == write.SourceOffset
            && _lastWrite.Version + 1 == write.Version;

        public bool TryPrepareJournal(WriteRange write)
        {
            if (CanCoalesce(write))
                return true;
            if (WriteCount >= _reservedRanges)
            {
                var capacity = _reservedRanges == 0 ? 4 : checked(_reservedRanges * 2);
                if (!Epoch.TryReserveRangeSlots(HistorySlotsPerRange * (capacity - _reservedRanges)))
                    return false;
                _reservedRanges = capacity;
            }
            if (WriteCount == 0 || _writes is { } existing && existing.Count < existing.Capacity)
                return true;

            var oldCapacity = _writes?.Capacity ?? 0;
            var newCapacity = oldCapacity == 0 ? 4 : checked(oldCapacity * 2);
            _journalMemory ??= tree.MemoryBudget.Reserve(0);
            _journalMemory.Grow((long)newCapacity * RangeBytes);
            try
            {
                if (_writes == null)
                    _writes = new List<WriteRange>(newCapacity) { _lastWrite };
                else
                    _writes.Capacity = newCapacity;
            }
            catch
            {
                _journalMemory.Resize((long)oldCapacity * RangeBytes);
                throw;
            }
            _journalMemory.Resize((long)newCapacity * RangeBytes);
            return true;
        }

        public async ValueTask<DescriptorReadBuffer> ReadAsync(DescriptorReadRequest request,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_state.IsClosed || mode != WritableFileOpenMode.ReadWrite)
                return DescriptorReadBuffer.Failure(ByteReadResult.ReadFailure);

            // The cursor only moves forward: written bytes are behind it, so unread bytes still
            // come from the captured source. No publication or full-file copy is needed to switch.
            _reader ??= new FileContentReader(source, tree.MemoryBudget);
            _borrowedRead = await _reader.ReadAsync(_position, request, cancellationToken).ConfigureAwait(false);
            if (!_borrowedRead.HasOwner)
                return _borrowedRead;
            return (_readBuffers ??= new(count =>
            {
                _borrowedRead.Consume(count);
                _borrowedRead.Dispose();
                _position += count;
            }, tree.MemoryBudget)).Borrow(_borrowedRead.Content, _borrowedRead.Result, canRetain: source.Blob == null);
        }

        public ValueTask<DescriptorReadInfo> GetReadInfoAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(default(DescriptorReadInfo));
        }

        public ValueTask<DescriptorReadAtResult> ReadAtAsync(long offset, Memory<byte> destination, CancellationToken cancellationToken)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(offset);
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(default(DescriptorReadAtResult));
        }

        public async ValueTask<bool> CloseAsync(CancellationToken cancellationToken)
        {
            if (!_state.TryBeginClose(cancellationToken))
                return false;
            var transferredSlots = 0;
            try
            {
                // Finalize both resources even when one close fails, preserving the first failure.
                ExceptionDispatchInfo? failure = null;
                try { _ = await descriptor.CloseAsync(CancellationToken.None).ConfigureAwait(false); }
                catch (Exception exception) { failure = ExceptionDispatchInfo.Capture(exception); }
                try
                {
                    if (_reader != null)
                        _ = await _reader.CloseAsync().ConfigureAwait(false);
                }
                catch (Exception exception) { failure ??= ExceptionDispatchInfo.Capture(exception); }
                failure?.Throw();
                var final = await descriptor.GetFinalValue(CancellationToken.None).ConfigureAwait(false);
                transferredSlots = await file.PublishAsync(this, final, tree).ConfigureAwait(false);
                if (mode == WritableFileOpenMode.ReadWrite)
                    _finalReadWriteContent = GetContentSource(file);
                _state.CompleteClose();
                return true;
            }
            catch
            {
                _state.FailClose();
                throw;
            }
            finally
            {
                ReleaseJournal(transferredSlots);
                file.FinishWriter(tree);
            }
        }

        private void ReleaseJournal(int transferredSlots)
        {
            _journalMemory?.Dispose();
            _journalMemory = null;
            _writes = null;
            _lastWrite = default;
            Epoch.ReleaseRangeSlots(HistorySlotsPerRange * _reservedRanges - transferredSlots,
                Epoch == file.CurrentWriteEpoch ? file.PublishedCapacity : 0);
            _reservedRanges = 0;
        }

        public ValueTask<FileContentSource> GetFinalValue(CancellationToken cancellationToken)
        {
            _state.RequireClosedSuccessfully(cancellationToken);
            return mode == WritableFileOpenMode.ReadWrite
                ? ValueTask.FromResult(_finalReadWriteContent)
                : descriptor.GetFinalValue(cancellationToken);
        }
    }

    /// <summary>Reads immutable content at increasing offsets for a read/write handle.</summary>
    private sealed class FileContentReader(FileContentSource content, IMemoryBudget memoryBudget)
    {
        private Stream? _stream;
        private StreamDescriptorReader? _reader;
        private long _position;

        private DescriptorReadBuffer _borrowedRead;
        private DescriptorReadBufferOwner? _readBuffers;

        public async ValueTask<DescriptorReadBuffer> ReadAsync(long offset,
            DescriptorReadRequest request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (offset < _position)
                throw new ArgumentOutOfRangeException(nameof(offset), "Content cursors cannot move backward.");
            if (offset >= content.ContentSize)
                return DescriptorReadBuffer.EndOfFile;
            var length = (int)Math.Min(request.MaximumBytes, content.ContentSize - offset);
            if (content.Blob is not { } blob)
            {
                _position = offset;
                return (_readBuffers ??= new(count => _position += count, memoryBudget)).Borrow(
                    content.InlineContent.Slice(checked((int)offset), length),
                    ByteReadResult.Success(length, offset + length == content.ContentSize), canRetain: true);
            }

            if (_reader == null)
            {
                var stream = await blob.OpenAsync(cancellationToken).ConfigureAwait(false);
                try { _reader = new StreamDescriptorReader(stream, DescriptorReader.BufferSize, memoryBudget); }
                catch { ResourceCleanup.Dispose(stream, operationFailed: true); throw; }
                _stream = stream;
            }
            _borrowedRead = await _reader.ReadForwardAsync(offset,
                new DescriptorReadRequest(Math.Min(request.MinimumBytes, length), length), cancellationToken)
                .ConfigureAwait(false);
            _position = offset;
            if (!_borrowedRead.HasOwner)
                return _borrowedRead;
            var result = _borrowedRead.Result;
            if (!result.IsError && offset + result.BytesRead == content.ContentSize)
                result = ByteReadResult.Success(result.BytesRead, reachedEoF: true);
            return (_readBuffers ??= new(count =>
            {
                _borrowedRead.Consume(count);
                _borrowedRead.Dispose();
                _position += count;
            }, memoryBudget)).Borrow(_borrowedRead.Content, result, canRetain: false);
        }

        public async ValueTask<bool> CloseAsync()
        {
            var stream = _stream;
            _stream = null;
            try
            {
                if (stream == null)
                    return false;
                await stream.DisposeAsync().ConfigureAwait(false);
                return true;
            }
            finally { _reader?.Dispose(); _reader = null; }
        }
    }

    private sealed class WriteRangeReader(FileContentSource content, byte[] buffer)
    {
        private static readonly ReadOnlyMemory<byte> Zeros = new byte[DescriptorReader.BufferSize];
        private Stream? _stream;
        private long _position;

        public async ValueTask CopyToAsync(IFileDescriptor output, long offset, long length)
        {
            var available = Math.Min(length, Math.Max(0, content.ContentSize - offset));
            if (available > 0 && content.Blob is { } blob)
            {
                _stream ??= await blob.OpenAsync(CancellationToken.None).ConfigureAwait(false);
                if (_stream.CanSeek && _position < offset)
                {
                    if (StreamSeeking.SeekTo(_stream, offset) is { } error)
                        throw new IOException(error.Message);
                    _position = offset;
                }
                while (_position < offset + available)
                {
                    var skip = _position < offset;
                    var remaining = skip ? offset - _position : offset + available - _position;
                    var count = await _stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)),
                        CancellationToken.None).ConfigureAwait(false);
                    if (count == 0)
                        throw new IOException("File content ended before the selected write range.");
                    if (!skip)
                        _ = await output.WriteAsync(buffer.AsMemory(0, count), CancellationToken.None).ConfigureAwait(false);
                    _position += count;
                }
            }
            else if (available > 0)
                _ = await output.WriteAsync(content.InlineContent.Slice(checked((int)offset), checked((int)available)),
                    CancellationToken.None).ConfigureAwait(false);
            length -= available;
            while (length > 0)
            {
                var count = (int)Math.Min(length, Zeros.Length);
                _ = await output.WriteAsync(Zeros[..count], CancellationToken.None).ConfigureAwait(false);
                length -= count;
            }
        }

        public async ValueTask<bool> CloseAsync()
        {
            var stream = _stream;
            _stream = null;
            if (stream == null)
                return false;
            await stream.DisposeAsync().ConfigureAwait(false);
            return true;
        }
    }
}
