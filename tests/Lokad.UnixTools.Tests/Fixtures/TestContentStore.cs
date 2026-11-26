using Lokad.ContentAddr;
using Lokad.ContentAddr.Memory;

namespace Lokad.UnixTools.Tests;

/// <summary>Shares store fault injection and work accounting across descriptor and FileTree tests.</summary>
internal sealed class TestContentStore : IStore
{
    private readonly MemoryStore _inner = new();
    private readonly bool _failCommit;
    private readonly bool _failDispose;
    private readonly List<TestContentWriter> _writers = [];
    private bool _firstWriterAvailable = true;

    public TestContentStore(bool failCommit, bool failDispose)
    {
        _failCommit = failCommit;
        _failDispose = failDispose;
        Writer = new TestContentWriter(_inner.StartWriting(), failCommit, failDispose);
    }

    public TestContentWriter Writer { get; private set; }
    public IReadOnlyList<TestContentWriter> Writers => _writers;
    public Action<TestContentWriter>? WriterStarted { get; init; }
    public IReadBlobRef this[Hash hash] => _inner[hash];
    public long Realm => 0;
    public bool IsSameStore(IReadOnlyStore other) => ReferenceEquals(this, other);

    public StoreWriter StartWriting()
    {
        if (!_firstWriterAvailable)
            Writer = new TestContentWriter(_inner.StartWriting(), _failCommit, _failDispose);
        _firstWriterAvailable = false;
        _writers.Add(Writer);
        WriterStarted?.Invoke(Writer);
        return Writer;
    }

    internal sealed class TestContentWriter(StoreWriter inner, bool failCommit, bool failDispose) : StoreWriter
    {
        public IOException CommitFailure { get; } = new("commit failed");
        public IOException DisposeFailure { get; } = new("dispose failed");
        public int DisposeCount { get; private set; }
        public int CommitCount { get; private set; }
        public int WriteCount { get; private set; }
        public long BytesWritten { get; private set; }
        public Action? BeforeCommit { get; set; }
        public Func<CancellationToken, Task>? BeforeCommitAsync { get; set; }
        public Action? BeforeWrite { get; set; }
        public Func<ReadOnlyMemory<byte>, CancellationToken, Task>? BeforeWriteAsync { get; set; }

        /// <inheritdoc />
        protected override async Task DoWriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancel)
        {
            BeforeWrite?.Invoke();
            WriteCount++;
            BytesWritten += buffer.Length;
            if (BeforeWriteAsync is { } beforeWrite)
                await beforeWrite(buffer, cancel);
            await inner.WriteAsync(buffer, cancel);
        }

        /// <inheritdoc />
        protected override async Task DoCommitAsync(Hash hash, IReadOnlyList<Hash> references, CancellationToken cancel)
        {
            CommitCount++;
            BeforeCommit?.Invoke();
            if (BeforeCommitAsync is { } beforeCommit)
                await beforeCommit(cancel);
            cancel.ThrowIfCancellationRequested();
            if (failCommit)
                throw CommitFailure;
            foreach (var reference in references)
                inner.AddReference(reference);
            await inner.CommitAsync(cancel);
        }

        /// <inheritdoc />
        public override void Dispose()
        {
            DisposeCount++;
            inner.Dispose();
            if (failDispose)
                throw DisposeFailure;
        }
    }
}

/// <summary>Shares stream failure injection and disposal accounting across descriptor tests.</summary>
internal sealed class TestContentReadStream(bool throwOnDispose) : MemoryStream
{
    public int DisposeCount { get; private set; }
    public bool IsReadable { get; init; } = true;
    public IOException? LengthFailure { get; init; }
    public Action<Memory<byte>>? BeforeRead { get; init; }

    public override long Length => LengthFailure is { } failure ? throw failure : base.Length;
    public override bool CanRead => IsReadable && base.CanRead;

    /// <inheritdoc />
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        BeforeRead?.Invoke(buffer);
        return base.ReadAsync(buffer, cancellationToken);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DisposeCount++;
            if (throwOnDispose)
                throw new IOException("close failed");
        }

        base.Dispose(disposing);
    }
}
