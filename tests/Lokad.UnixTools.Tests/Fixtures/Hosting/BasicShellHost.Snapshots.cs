using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Tree;

namespace Lokad.UnixTools;

public sealed partial class BasicShellHost
{
    private FileSnapshot CaptureNullDevice() =>
        new HostFileSnapshot(this, new FileTreeContentHandle(0, ReadOnlyMemory<byte>.Empty, null)) { IsDevNull = true };

    /// <inheritdoc />
    public async Task<FileOpenResult> OpenReadAsync(
        FileSnapshot file, FileReadOpenMode mode, CancellationToken cancellationToken)
    {
        Counters?.Open();
        if (file is not HostFileSnapshot read || read.Owner != this)
            throw new ArgumentException("The snapshot belongs to another host.", nameof(file));
        if (mode is not (FileReadOpenMode.Deferred or FileReadOpenMode.Immediate))
            throw new ArgumentOutOfRangeException(nameof(mode));
        cancellationToken.ThrowIfCancellationRequested();
        if (read.IsDevNull)
            return FileOpenResult.Opened(FileDescriptor.ForDevNull(FileOpenMode.Read), readSize: 0);
        try
        {
            return await OpenDescriptorAsync(OpenAsync, fileTreeAccess: null, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or PermissionDeniedException or UnauthorizedAccessException or MissingPathException)
        {
            return FileOpenResult.Failed(OperationError.FromException(ex));
        }

        async Task<(IFileDescriptor? Descriptor, OperationError? Error)> OpenAsync()
        {
            var descriptor = await read.Snapshot.TryOpenDescriptorAsync(FileTree.Store, MemoryBudget, mode, cancellationToken).ConfigureAwait(false);
            return (descriptor, descriptor == null ? new OperationError("selected version unavailable\n") : null);
        }
    }

    private sealed class HostFileSnapshot(BasicShellHost owner, FileTreeContentHandle content)
        : FileSnapshot(content.Size, content.HasInMemory)
    {
        public BasicShellHost Owner { get; } = owner;
        public FileTreeContentHandle Snapshot { get; } = content;
        public bool IsDevNull { get; init; }

        public override bool Equals(object? obj) => obj is HostFileSnapshot other
            && Owner == other.Owner && IsDevNull == other.IsDevNull
            && Snapshot.Size == other.Snapshot.Size
            && Snapshot.InMemory.Equals(other.Snapshot.InMemory)
            && ReferenceEquals(Snapshot.Blob, other.Snapshot.Blob)
            && ReferenceEquals(Snapshot.Reference, other.Snapshot.Reference);

        public override int GetHashCode() => HashCode.Combine(Owner, IsDevNull,
            Snapshot.Size, Snapshot.InMemory, Snapshot.Blob, Snapshot.Reference);
    }
}
