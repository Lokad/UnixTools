using System;
using Lokad.UnixTools.Hosting;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.ContentAddr;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Files;

/// <summary>
/// Implements a descriptor backed by inline content or a content-addressable blob.
/// </summary>
/// <remarks>
/// Publishing a changed blob commits an immutable full-file version. The next append must seed
/// a new writer from that version: store work is proportional to the sum of published version sizes.
/// Unchanged observations reuse the committed blob. Memory remains bounded by the inline threshold
/// and the store copy buffer; alternating small writes and publication can still incur quadratic I/O.
/// Callers must serialize operations and close the descriptor after any failed store operation.
/// </remarks>
public sealed class BlobFileDescriptor : IFileContentDescriptor
{
    private const int InlineLimitBytes = 1024 * 1024;
    private const int MaxReadBufferSizeBytes = 4 * 1024 * 1024;
    private const int AppendSourceBufferBytes = 8192;

    /// <summary>The shared allowance for read buffers, writes, and retained snapshots.</summary>
    public required IMemoryBudget MemoryBudget { get; init; }

    /// <summary>Whether writing must publish to the store even when output fits in memory.</summary>
    internal bool ForceBlobContent { get; init; }

    /// <summary>
    /// Store used to create writers for blob output,
    /// and to resolve the blob produced when such a writer is committed.
    /// </summary>
    private readonly IStore _store;

    /// <summary>
    /// Immutable source content supplied at construction, represented by exactly one inline or
    /// blob-backed variant and used to seed the descriptor when it first enters read or write mode.
    /// </summary>
    private readonly SourceContent _source;

    /// <summary>
    /// Indicates whether entering write mode appends the source content or starts from an empty file.
    /// </summary>
    private readonly bool _includeSourceOnWrite;

    /// <summary>
    /// Current lifecycle phase. The active variant owns all resources for that phase and is replaced
    /// when the descriptor first reads or writes and when it closes. Write publication changes the
    /// storage variant owned by the active writing phase.
    /// </summary>
    private DescriptorState _state = UnusedState.Instance;
    private FileDescriptorState _closeState;

    /// <summary>
    /// Initializes a new instance of the <see cref="BlobFileDescriptor"/> class from inline content.
    /// </summary>
    /// <param name="store">The content-addressable store to use for blob writes.</param>
    /// <param name="content">The inline content.</param>
    /// <param name="includeSourceOnWrite"> If true, writing appends. If false, writing truncates existing content. </param>
    public BlobFileDescriptor(IStore store, ReadOnlyMemory<byte> content, bool includeSourceOnWrite)
    {
        _store = store;
        _source = new InlineSourceContent(content);
        _includeSourceOnWrite = includeSourceOnWrite;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="BlobFileDescriptor"/> class from a blob reference.
    /// </summary>
    /// <param name="store">The content-addressable store to use for blob writes.</param>
    /// <param name="blob">The blob reference.</param>
    /// <param name="size">The blob size in bytes.</param>
    /// <param name="includeSourceOnWrite"> If true, writing appends. If false, writing truncates existing content. </param>
    public BlobFileDescriptor(IStore store, IReadBlobRef blob, long size, bool includeSourceOnWrite)
    {
        if (size < 0)
            throw new ArgumentOutOfRangeException(nameof(size), "File size must be non-negative.");

        _store = store;
        _source = new BlobSourceContent(blob, size);
        _includeSourceOnWrite = includeSourceOnWrite;
    }

    /// <summary>Writes directly to store-owned storage without allocating an inline output buffer.</summary>
    internal static BlobFileDescriptor CreateStreamingBlobWriter(IStore store, IMemoryBudget memoryBudget) =>
        new(store, ReadOnlyMemory<byte>.Empty, includeSourceOnWrite: false)
        {
            MemoryBudget = memoryBudget,
            _state = new WritingState(forceBlobContent: true, new StoreWriterStorage(store.StartWriting()))
        };

    /// <summary>
    /// Gets a value indicating whether the descriptor entered read mode.
    /// </summary>
    public bool IsReadMode => _state.Mode == DescriptorMode.Read;

    /// <summary>
    /// Gets a value indicating whether the descriptor entered write mode.
    /// </summary>
    public bool IsWriteMode => _state.Mode == DescriptorMode.Write;

    /// <inheritdoc />
    long IFileContentDescriptor.CurrentLength
    {
        get
        {
            RequireUsableContent();
            return _state switch
            {
                WritingState writing => writing.Storage switch
                {
                    InlineWriteStorage inline => inline.Buffer.Length,
                    StoreWriterStorage writer => writer.Writer.Size,
                    CommittedBlobStorage committed => committed.Size,
                    _ => throw new InvalidOperationException("Unknown write storage kind.")
                },
                ClosedState { Mode: DescriptorMode.Write } closed => closed.Content.ContentSize,
                _ => _source.Length
            };
        }
    }

    /// <summary>
    /// Gets the inline content written when the descriptor closed in write mode.
    /// </summary>
    public ReadOnlyMemory<byte> WrittenInline =>
        _state is ClosedState { Mode: DescriptorMode.Write } closed
        && closed.Content.Kind == FileContentSourceKind.Inline
            ? closed.Content.InlineContent
            : ReadOnlyMemory<byte>.Empty;

    /// <inheritdoc />
    /// <remarks>
    /// The first append enters write mode and optionally seeds the output with the original source.
    /// Appending fails after the descriptor has entered read mode or has closed.
    /// </remarks>
    public async ValueTask<DescriptorWriteResult> WriteAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_closeState.IsClosed || _state is ReadingState)
            return DescriptorWriteResult.WriteFailure;
        RequireUsableContent();

        if (_state is UnusedState)
        {
            var created = new WritingState(ForceBlobContent, new InlineWriteStorage(MemoryBudget, ForceBlobContent));
            try
            {
                await WriteInitialContentAsync(created, cancellationToken).ConfigureAwait(false);
                _state = created;
            }
            catch
            {
                if (created.Storage is StoreWriterStorage active)
                    ResourceCleanup.Dispose(active.Writer, operationFailed: true);
                if (created.Storage is InlineWriteStorage inline)
                    inline.Buffer.Dispose();

                throw;
            }
        }

        var writing = (WritingState)_state;
        await AppendToOutputAsync(writing, content, cancellationToken).ConfigureAwait(false);
        return DescriptorWriteResult.Open;

        // Writes the original source into the current output when the first append enters write mode.
        async ValueTask WriteInitialContentAsync(
            WritingState state,
            CancellationToken token)
        {
            if (!_includeSourceOnWrite)
                return;

            if (_source is InlineSourceContent inlineSource)
            {
                await AppendToOutputAsync(state, inlineSource.Content, token).ConfigureAwait(false);
                return;
            }

            if (_source is not BlobSourceContent blobSource)
                throw new InvalidOperationException("Unknown source content kind.");

            using var stream = await blobSource.Blob.OpenAsync(token).ConfigureAwait(false);
            using var reservation = MemoryBudget.Reserve(AppendSourceBufferBytes);
            var buffer = new byte[AppendSourceBufferBytes];
            while (true)
            {
                var read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
                if (read <= 0)
                    break;

                await AppendToOutputAsync(state, buffer.AsMemory(0, read), token).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc />
    public async ValueTask<DescriptorReadInfo> GetReadInfoAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var reading = await GetReadingStateAsync(cancellationToken).ConfigureAwait(false);
        if (reading == null)
            return DescriptorReadInfo.Failure(OperationError.BadFileDescriptor);
        var info = reading.Reader.GetReadInfo();
        return info.SupportsReadAt ? info : DescriptorReadInfo.Sequential(_source.Length);
    }

    /// <inheritdoc />
    public async ValueTask<DescriptorReadAtResult> ReadAtAsync(long offset, Memory<byte> destination, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        if (destination.IsEmpty)
            throw new ArgumentException("Destination must not be empty.", nameof(destination));
        cancellationToken.ThrowIfCancellationRequested();
        var reading = await GetReadingStateAsync(cancellationToken).ConfigureAwait(false);
        return reading == null ? DescriptorReadAtResult.Failure(OperationError.BadFileDescriptor)
            : await reading.Reader.ReadAtAsync(offset, destination, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask<DescriptorReadBuffer> ReadAsync(DescriptorReadRequest request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var reading = await GetReadingStateAsync(cancellationToken).ConfigureAwait(false);
        return reading == null ? DescriptorReadBuffer.Failure(ByteReadResult.ReadFailure)
            : await reading.Reader.ReadAsync(request, cancellationToken).ConfigureAwait(false);
    }

    // Open one shared byte cursor unless writing or close has begun.
    private async ValueTask<ReadingState?> GetReadingStateAsync(CancellationToken cancellationToken)
    {
        if (_closeState.IsClosed || _state is WritingState)
            return null;
        RequireUsableContent();
        if (_state is ReadingState reading)
            return reading;

        try
        {
            Stream stream = _source switch
            {
                BlobSourceContent blob => await blob.Blob.OpenAsync(cancellationToken).ConfigureAwait(false),
                InlineSourceContent inline => OpenInlineStream(inline.Content),
                _ => throw new InvalidOperationException("Unknown source content kind.")
            };
            try
            {
                var created = new ReadingState(stream, GetReadBufferSize(stream), MemoryBudget);
                _state = created;
                return created;
            }
            catch
            {
                ResourceCleanup.Dispose(stream, operationFailed: true);
                throw;
            }
        }
        catch
        {
            _state = FaultedState.Instance;
            throw;
        }

        static Stream OpenInlineStream(ReadOnlyMemory<byte> content)
        {
            if (MemoryMarshal.TryGetArray(content, out var segment)
                && segment.Array is { } array)
            {
                return new MemoryStream(array, segment.Offset, segment.Count,
                    writable: false, publiclyVisible: true);
            }

            return new MemoryStream(content.ToArray(), writable: false);
        }

        int GetReadBufferSize(Stream source)
        {
            long size;
            try
            {
                size = source.Length;
            }
            catch (NotSupportedException)
            {
                size = _source.Length;
            }
            return checked((int)Math.Clamp(size, 1, MaxReadBufferSizeBytes));
        }
    }


    /// <inheritdoc />
    public async ValueTask<bool> CloseAsync(CancellationToken cancellationToken)
    {
        if (!_closeState.TryBeginClose(cancellationToken))
            return false;

        if (_state is FaultedState)
        {
            // Failed initialization already disposed its uninstalled resources; content stays unavailable.
            _closeState.CompleteClose();
            return true;
        }

        try
        {
            var mode = _state.Mode;
            FileContentSource final;
            var finalized = false;
            try
            {
                if (_state is WritingState writing)
                {
                    await CommitWriterAsync(writing, CancellationToken.None).ConfigureAwait(false);
                    final = writing.Storage is InlineWriteStorage inline
                        ? FileContentSource.FromInline(inline.Buffer.DetachSnapshot())
                        : GetWriteContentSource(writing.Storage);
                }
                else
                {
                    final = GetOriginalSource();
                }
                finalized = true;
            }
            finally
            {
                try
                {
                    if (_state is WritingState { Storage: StoreWriterStorage active })
                        active.Writer.Dispose();
                    if (_state is ReadingState reading)
                    {
                        try
                        {
                            reading.Stream.Dispose();
                        }
                        finally
                        {
                            reading.Reader.Dispose();
                        }
                    }
                }
                catch when (!finalized)
                {
                    // Preserve the finalization failure while still attempting owned-resource disposal.
                }
                finally
                {
                    if (_state is WritingState { Storage: InlineWriteStorage remaining })
                        remaining.Buffer.Dispose();
                }
            }

            _state = new ClosedState(mode, final);
            _closeState.CompleteClose();
            return true;
        }
        catch
        {
            _state = FaultedState.Instance;
            _closeState.FailClose();
            throw;
        }
    }

    /// <inheritdoc />
    public ValueTask<FileContentSource> GetFinalValue(CancellationToken cancellationToken)
    {
        _closeState.RequireClosedSuccessfully(cancellationToken);
        RequireUsableContent();

        if (_state is not ClosedState closed)
            throw new InvalidOperationException("Descriptor must be closed before retrieving final content.");

        return ValueTask.FromResult(closed.Content);
    }

    /// <inheritdoc />
    async ValueTask<FileContentSource> IFileContentDescriptor.GetCurrentValue(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RequireUsableContent();

        if (_closeState.IsClosed)
            return await GetFinalValue(cancellationToken).ConfigureAwait(false);

        if (_state is not WritingState writing)
            return GetOriginalSource();

        await CommitWriterAsync(writing, cancellationToken).ConfigureAwait(false);
        return GetWriteContentSource(writing.Storage);
    }

    private void RequireUsableContent()
    {
        if (_state is FaultedState)
            throw new InvalidOperationException("Content is unavailable because the descriptor faulted.");
    }

    /// <summary>
    /// Appends data to the current output, switching storage variants when needed.
    /// </summary>
    private async ValueTask AppendToOutputAsync(
        WritingState state,
        ReadOnlyMemory<byte> content,
        CancellationToken cancellationToken)
    {
        if (content.IsEmpty)
            return;

        switch (state.Storage)
        {
            case InlineWriteStorage inline:
                if ((long)inline.Buffer.Length + content.Length <= InlineLimitBytes)
                {
                    inline.Buffer.Append(content);
                    return;
                }

                await SwitchInlineToWriterAsync(state, inline, content, cancellationToken).ConfigureAwait(false);
                return;
            case StoreWriterStorage writer:
                await writer.Writer.WriteAsync(content, cancellationToken).ConfigureAwait(false);
                return;
            case CommittedBlobStorage committed:
                await ResumeCommittedWriterAsync(committed, content, cancellationToken).ConfigureAwait(false);
                return;
            default:
                throw new InvalidOperationException("Unknown write storage kind.");
        }

        // Resumes appending after publication by seeding a new writer with the committed snapshot.
        async ValueTask ResumeCommittedWriterAsync(
            CommittedBlobStorage committed,
            ReadOnlyMemory<byte> appended,
            CancellationToken token)
        {
            var writer = _store.StartWriting();
            try
            {
                using var stream = await committed.Blob.OpenAsync(token).ConfigureAwait(false);
                await writer.WriteAsync(stream.ReadAsync, committed.Size, token).ConfigureAwait(false);

                await writer.WriteAsync(appended, token).ConfigureAwait(false);
                state.Storage = new StoreWriterStorage(writer);
            }
            catch
            {
                ResourceCleanup.Dispose(writer, operationFailed: true);
                throw;
            }
        }
    }

    /// <summary>Switches to a store writer when the buffer fills or blob publication is required.</summary>
    private async ValueTask SwitchInlineToWriterAsync(
        WritingState state,
        InlineWriteStorage inline,
        ReadOnlyMemory<byte> appended,
        CancellationToken cancellationToken)
    {
        var writer = _store.StartWriting();
        try
        {
            var existing = inline.Buffer.ToMemory();
            if (!existing.IsEmpty)
                await writer.WriteAsync(existing, cancellationToken).ConfigureAwait(false);

            if (!appended.IsEmpty)
                await writer.WriteAsync(appended, cancellationToken).ConfigureAwait(false);
            state.Storage = new StoreWriterStorage(writer);
            inline.Buffer.Dispose();
        }
        catch
        {
            ResourceCleanup.Dispose(writer, operationFailed: true);
            throw;
        }
    }

    /// <summary>
    /// Commits streaming output into a stable content-addressed storage variant.
    /// </summary>
    private async ValueTask CommitWriterAsync(WritingState state, CancellationToken cancellationToken)
    {
        if (state.ForceBlobContent && state.Storage is InlineWriteStorage inline)
            await SwitchInlineToWriterAsync(state, inline, ReadOnlyMemory<byte>.Empty, cancellationToken).ConfigureAwait(false);

        if (state.Storage is not StoreWriterStorage active)
            return;

        var written = await active.Writer.CommitAsync(cancellationToken).ConfigureAwait(false);
        var blob = _store[written.Hash];
        state.Storage = new CommittedBlobStorage(blob, written.Size);
        active.Writer.Dispose();
    }

    private FileContentSource GetOriginalSource() => _source switch
    {
        InlineSourceContent inline => FileContentSource.FromInline(inline.Content),
        BlobSourceContent blob => FileContentSource.FromBlob(blob.Blob, blob.Length),
        _ => throw new InvalidOperationException("Unknown source content kind.")
    };

    private static FileContentSource GetWriteContentSource(WriteStorage storage) => storage switch
    {
        InlineWriteStorage inline => FileContentSource.FromInline(inline.Buffer.ToMemory()),
        CommittedBlobStorage committed => FileContentSource.FromBlob(committed.Blob, committed.Size),
        StoreWriterStorage => throw new InvalidOperationException("Store writer must be committed before publication."),
        _ => throw new InvalidOperationException("Unknown write storage kind.")
    };

    /// <summary>
    /// Represents exactly one immutable source backing. Derived variants must expose a complete,
    /// readable source without relying on fields owned by another variant.
    /// </summary>
    private abstract class SourceContent(long length)
    {
        public long Length { get; } = length;
    }

    /// <summary> Represents immutable source content held directly in memory. </summary>
    private sealed class InlineSourceContent(ReadOnlyMemory<byte> content) : SourceContent(content.Length)
    {
        public ReadOnlyMemory<byte> Content { get; } = content;
    }

    /// <summary> Represents immutable source content held in the content-addressable store. </summary>
    private sealed class BlobSourceContent(IReadBlobRef blob, long length) : SourceContent(length)
    {
        public IReadBlobRef Blob { get; } = blob;
    }

    /// <summary>
    /// Represents one descriptor lifecycle phase. Derived variants own every resource required
    /// by their phase so transitions replace the whole state instead of clearing nullable fields.
    /// </summary>
    private abstract class DescriptorState(DescriptorMode mode)
    {
        public DescriptorMode Mode { get; } = mode;
    }

    /// <summary> Represents a descriptor that has not entered read or write mode. </summary>
    private sealed class UnusedState : DescriptorState
    {
        private UnusedState() : base(DescriptorMode.None)
        {
        }

        public static UnusedState Instance { get; } = new();
    }

    /// <summary>Failed initialization or close owns no resources and cannot publish or resume content.</summary>
    private sealed class FaultedState : DescriptorState
    {
        private FaultedState() : base(DescriptorMode.None)
        {
        }

        public static FaultedState Instance { get; } = new();
    }

    /// <summary>Owns the source stream and its shared byte cursor.</summary>
    private sealed class ReadingState(Stream stream, int bufferSize, IMemoryBudget memoryBudget) : DescriptorState(DescriptorMode.Read)
    {
        public Stream Stream { get; } = stream;
        public StreamDescriptorReader Reader { get; } = new(stream, bufferSize, memoryBudget);
    }

    /// <summary> Owns exactly one mutable output backing in write mode. </summary>
    private sealed class WritingState(bool forceBlobContent, WriteStorage storage) : DescriptorState(DescriptorMode.Write)
    {
        /// <summary>Whether publication must release the inline buffer even for small outputs.</summary>
        public bool ForceBlobContent { get; } = forceBlobContent;

        /// <summary>
        /// Gets or sets the active backing, which changes when inline output spills to the store or
        /// streaming output is committed for publication.
        /// </summary>
        public WriteStorage Storage { get; set; } = storage;
    }

    /// <summary> Retains the final content after all phase-specific resources have been released. </summary>
    private sealed class ClosedState(DescriptorMode mode, FileContentSource content) : DescriptorState(mode)
    {
        public FileContentSource Content { get; } = content;
    }

    /// <summary>
    /// Represents exactly one mutable-output backing. Derived variants must report their content
    /// through the matching branch in <see cref="GetWriteContentSource"/> and their byte length
    /// through the matching branch of <see cref="IFileContentDescriptor.CurrentLength"/>.
    /// </summary>
    private abstract class WriteStorage;

    /// <summary>
    /// Buffers output inline while its total length remains at or below one mebibyte.
    /// </summary>
    private sealed class InlineWriteStorage(IMemoryBudget memoryBudget, bool forceBlobContent) : WriteStorage
    {
        // Forced publication always awaits the upload before releasing this staging buffer.
        // Ordinary inline data can escape into a long-lived file snapshot.
        public ByteMemoryBuilder Buffer { get; } = forceBlobContent
            ? ByteMemoryBuilder.CreateScratch(memoryBudget)
            : new ByteMemoryBuilder(ByteMemoryBuilder.DefaultCapacity, memoryBudget);
    }

    /// <summary>
    /// Owns the store writer used for streaming output until publication.
    /// </summary>
    private sealed class StoreWriterStorage(StoreWriter writer) : WriteStorage
    {
        public StoreWriter Writer { get; } = writer;
    }

    /// <summary>
    /// Retains a stable blob snapshot after streaming output has been published or finalized.
    /// </summary>
    private sealed class CommittedBlobStorage(IReadBlobRef blob, long size) : WriteStorage
    {
        public IReadBlobRef Blob { get; } = blob;

        public long Size { get; } = size;
    }

    private enum DescriptorMode
    {
        None,
        Read,
        Write
    }
}
