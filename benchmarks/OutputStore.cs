using Lokad.ContentAddr;
using Lokad.ContentAddr.Memory;

namespace Lokad.UnixTools.Benchmarks;

/// <summary>One invocation's committed file contents, separate from the host's reusable staging buffers.</summary>
internal sealed class OutputStore : IStore
{
    private readonly Dictionary<Hash, byte[]> _files = [];
    private readonly Dictionary<Hash, IReadOnlyList<Hash>> _references = [];

    internal bool HasFiles => _files.Count != 0;

    public long Realm => 0;
    public bool IsSameStore(IReadOnlyStore other) => ReferenceEquals(other, this);
    public IReadBlobRef this[Hash hash] => new InMemoryBlobRef(_files, hash, _references);
    public StoreWriter StartWriting() => new Writer(this);

    private sealed class Writer(OutputStore store) : StoreWriter
    {
        private readonly MemoryStream _content = new();

        protected override Task DoWriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancel) =>
            _content.WriteAsync(buffer, cancel).AsTask();

        protected override Task DoCommitAsync(Hash hash, IReadOnlyList<Hash> references, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            // StoreWriter has finished hashing and disallows further writes. A staged
            // file usually fills its array exactly, so the store can take ownership.
            var bytes = _content.Capacity == _content.Length ? _content.GetBuffer() : _content.ToArray();
            // InMemoryBlobRef synchronizes readers on the same dictionary.
            lock (store._files)
            {
                store._files[hash] = bytes;
                if (references.Count != 0 && !store._references.ContainsKey(hash))
                    store._references.Add(hash, references.ToArray());
            }
            return Task.CompletedTask;
        }

        public override void Dispose()
        {
            _content.Dispose();
            base.Dispose();
        }
    }
}
