using Lokad.UnixTools.Hosting.Memory;
using System.Threading;
using System.Threading.Tasks;
using Lokad.ContentAddr;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tree;

public readonly partial struct FileTreeContentHandle
{
    /// <summary>Opens an independent read-only cursor, without consulting mutable tree state.</summary>
    /// <param name="mode">
    /// Immediate opens start blob retrieval so failures belong to the scheduled open.
    /// Deferred opens may wait until the first read, allowing size-only consumers.
    /// </param>
    internal async Task<IFileDescriptor?> TryOpenDescriptorAsync(
        IStore store, IMemoryBudget memoryBudget, FileReadOpenMode mode, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (InMemory is { } bytes)
            return new ReadOnlyFileDescriptor(new InMemoryDescriptor(bytes, includeSourceOnWrite: true, memoryBudget), Size);

        // A size-only consumer can close a blob descriptor without ever retrieving the blob.
        if (mode == FileReadOpenMode.Deferred && Blob is { } blob && Size is { } size)
            return new ReadOnlyFileDescriptor(new BlobFileDescriptor(store, blob, size, includeSourceOnWrite: true) { MemoryBudget = memoryBudget }, size);

        var stream = Blob is { } storedBlob
            ? await storedBlob.OpenAsync(cancellationToken).ConfigureAwait(false)
            : Reference is { } reference
                ? await reference.TryOpenReadAsync(cancellationToken).ConfigureAwait(false)
                : null;
        if (stream == null)
            return null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            return new ReadOnlyFileDescriptor(new StreamFileDescriptor(stream, memoryBudget), Size);
        }
        catch
        {
            try { await stream.DisposeAsync().ConfigureAwait(false); }
            catch { /* Preserve the failure to construct the descriptor. */ }
            throw;
        }
    }
}
