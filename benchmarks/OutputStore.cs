using Lokad.ContentAddr;

namespace Lokad.UnixTools.Benchmarks;

/// <summary>One invocation's committed file contents, separate from the host's reusable staging buffers.</summary>
internal sealed class OutputStore : IStore
{
    private readonly Dictionary<Hash, Blob> _files = [];

    internal bool HasFiles
    {
        get { lock (_files) return _files.Count != 0; }
    }

    public long Realm => 0;
    public bool IsSameStore(IReadOnlyStore other) => ReferenceEquals(other, this);
    public IReadBlobRef this[Hash hash] => new Reference(this, hash);
    public StoreWriter StartWriting() => new Writer(this);

    private sealed record Blob(byte[] First, byte[][] Rest, long Length, IReadOnlyList<Hash> References)
    {
        public Stream Open() => Rest.Length == 0 ? new MemoryStream(First, writable: false) : new BlockStream(this);
    }

    private sealed class Reference(OutputStore store, Hash hash) : IReadBlobRef
    {
        public Hash Hash => hash;

        private Blob Resolve(CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            lock (store._files)
                return store._files.TryGetValue(hash, out var file) ? file : throw new NoSuchBlobException("in-memory", hash);
        }

        public Task<bool> ExistsAsync(CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            lock (store._files)
                return Task.FromResult(store._files.ContainsKey(hash));
        }

        public Task<long> GetSizeAsync(CancellationToken cancel) => Task.FromResult(Resolve(cancel).Length);
        public Task<Stream> OpenAsync(CancellationToken cancel) => Task.FromResult(Resolve(cancel).Open());
        public Task<IReadOnlyList<Hash>> GetReferencesAsync(CancellationToken cancel) =>
            Task.FromResult(Resolve(cancel).References);
    }

    private sealed class Writer(OutputStore store) : StoreWriter
    {
        private byte[] _first = [];
        private List<byte[]>? _rest;
        private int _available;

        protected override Task DoWriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if (buffer.IsEmpty) return Task.CompletedTask;

            // Staged files normally arrive in a single write. Copy the borrowed bytes
            // exactly once and overwrite the entire array before it can be published.
            if (_first.Length == 0)
            {
                _first = GC.AllocateUninitializedArray<byte>(buffer.Length);
                buffer.Span.CopyTo(_first);
                return Task.CompletedTask;
            }

            // A streaming file keeps its first block and grows without recopying any prefix.
            // Small writes should not retain a quarter mebibyte for a short suffix.
            var blockSize = Math.Clamp(_first.Length, 4096, 256 * 1024);
            _rest ??= [];
            while (!buffer.IsEmpty)
            {
                if (_available == 0)
                {
                    _rest.Add(GC.AllocateUninitializedArray<byte>(blockSize));
                    _available = blockSize;
                }
                var count = Math.Min(buffer.Length, _available);
                buffer.Span[..count].CopyTo(_rest[^1].AsSpan(blockSize - _available));
                _available -= count;
                buffer = buffer[count..];
            }
            return Task.CompletedTask;
        }

        protected override Task DoCommitAsync(Hash hash, IReadOnlyList<Hash> references, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            // Validate the readable prefix before exposing any partially filled block.
            var length = _first.LongLength + (_rest == null ? 0L : _rest.Count * _rest[0].LongLength - _available);
            if (length != Size)
                throw new InvalidDataException("Stored bytes differ from the length hashed by the writer.");

            // StoreWriter has finished hashing and disallows further writes. Keep the
            // first nonempty reference list even across duplicate publications.
            lock (store._files)
            {
                if (!store._files.TryGetValue(hash, out var file))
                    store._files.Add(hash, new Blob(_first, _rest?.ToArray() ?? [], length, SnapshotReferences()));
                else if (file.References.Count == 0 && references.Count != 0)
                    store._files[hash] = file with { References = SnapshotReferences() };
            }
            return Task.CompletedTask;

            IReadOnlyList<Hash> SnapshotReferences() =>
                references.Count == 0 ? [] : Array.AsReadOnly(references.ToArray());
        }
    }

    /// <summary>Independent read cursor over immutable blocks. The last block can have unused capacity.</summary>
    private sealed class BlockStream(Blob file) : Stream
    {
        private long _position;
        private bool _closed;
        public override bool CanRead => !_closed;
        public override bool CanSeek => !_closed;
        public override bool CanWrite => false;

        public override long Length
        {
            get
            {
                ObjectDisposedException.ThrowIf(_closed, this);
                return file.Length;
            }
        }

        public override long Position
        {
            get
            {
                ObjectDisposedException.ThrowIf(_closed, this);
                return _position;
            }
            set
            {
                ArgumentOutOfRangeException.ThrowIfNegative(value);
                ObjectDisposedException.ThrowIf(_closed, this);
                _position = value;
            }
        }

        public override long Seek(long offset, SeekOrigin origin)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            var start = origin switch
            {
                SeekOrigin.Begin => 0,
                SeekOrigin.Current => _position,
                SeekOrigin.End => file.Length,
                _ => throw new ArgumentOutOfRangeException(nameof(origin))
            };
            if (offset < -start || offset > long.MaxValue - start)
                throw new IOException("Invalid seek position.");
            return _position = start + offset;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            ValidateBufferArguments(buffer, offset, count);
            return Read(buffer.AsSpan(offset, count));
        }

        public override int Read(Span<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(_closed, this);
            var blockSize = file.Rest[0].Length;
            var count = 0;
            while (!buffer.IsEmpty && _position < file.Length)
            {
                var tail = _position - file.First.Length;
                var source = tail < 0
                    ? file.First.AsSpan((int)_position)
                    : file.Rest[(int)(tail / blockSize)].AsSpan((int)(tail % blockSize));
                var n = (int)Math.Min(file.Length - _position, Math.Min(source.Length, buffer.Length));
                source[..n].CopyTo(buffer);
                _position += n;
                count += n;
                buffer = buffer[n..];
            }
            return count;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken) =>
            cancellationToken.IsCancellationRequested
                ? ValueTask.FromCanceled<int>(cancellationToken)
                : ValueTask.FromResult(Read(buffer.Span));

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            _closed = true;
            base.Dispose(disposing);
        }
    }
}
