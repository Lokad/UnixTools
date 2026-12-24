using Lokad.ContentAddr;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tree;

namespace Lokad.UnixTools.Benchmarks;

/// <summary>One invocation's file payloads. The host tree still owns all logical names and metadata.</summary>
internal sealed class TmpfsOutputs : IDisposable
{
    private readonly Workspace _workspace = new();
    private int _next;
    private int _closedFiles;

    internal int ClosedFileCount => Volatile.Read(ref _closedFiles);

    // Each open gets an independent file so that a later truncate cannot mutate an earlier snapshot.
    internal IFileDescriptor Open() =>
        new Output(this, Path.Combine(_workspace.Root, Interlocked.Increment(ref _next).ToString()));

    public void Dispose() => _workspace.Dispose();

    private sealed class Output(TmpfsOutputs owner, string path) : IFileDescriptor
    {
        private FileDescriptorState _state;
        private FileStream? _file;
        private long _length;

        // The tree writes an empty buffer before registering the descriptor. Defer ownership
        // of a real handle until the first payload or close, including for an empty file.
        private FileStream File => _file ??= new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1);

        public ValueTask<DescriptorWriteResult> WriteAsync(ReadOnlyMemory<byte> content, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (_state.IsClosed) return ValueTask.FromResult(DescriptorWriteResult.WriteFailure);
            if (!content.IsEmpty)
            {
                File.Write(content.Span);
                _length += content.Length;
            }
            return ValueTask.FromResult(DescriptorWriteResult.Open);
        }

        public ValueTask<bool> CloseAsync(CancellationToken token)
        {
            var closed = _state.Close(token, () => File.Dispose());
            if (closed)
                Interlocked.Increment(ref owner._closedFiles);
            return ValueTask.FromResult(closed);
        }

        public ValueTask<FileContentSource> GetFinalValue(CancellationToken token)
        {
            _state.RequireClosedSuccessfully(token);
            return ValueTask.FromResult(FileContentSource.FromBlob(new Snapshot(path, _length), _length));
        }

        public ValueTask<DescriptorReadBuffer> ReadAsync(DescriptorReadRequest request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return ValueTask.FromResult(DescriptorReadBuffer.Failure(ByteReadResult.ReadFailure));
        }

        public ValueTask<DescriptorReadInfo> GetReadInfoAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return ValueTask.FromResult(default(DescriptorReadInfo));
        }

        public ValueTask<DescriptorReadAtResult> ReadAtAsync(long offset, Memory<byte> destination, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return ValueTask.FromResult(default(DescriptorReadAtResult));
        }
    }

    // The tree can reopen a snapshot for verification without requesting a content address.
    private sealed class Snapshot(string path, long length) : IReadBlobRef
    {
        public Hash Hash => throw new InvalidOperationException("The tmpfs control cannot use content addresses.");

        public Task<bool> ExistsAsync(CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            return Task.FromResult(File.Exists(path));
        }

        public Task<long> GetSizeAsync(CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            return Task.FromResult(length);
        }

        public Task<Stream> OpenAsync(CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            return Task.FromResult<Stream>(File.OpenRead(path));
        }

        public Task<IReadOnlyList<Hash>> GetReferencesAsync(CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            return Task.FromResult<IReadOnlyList<Hash>>([]);
        }
    }
}
