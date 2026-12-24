using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Tree;

namespace Lokad.UnixTools.Tree;

public sealed partial class FileTree
{
    private static readonly FilePathInfo NullDeviceInfo = new(FilePathKind.CharacterDevice,
        new FileMetadata(0, DateTimeOffset.UnixEpoch, FileAccessRights.Read | FileAccessRights.Write,
            DateTimeOffset.UnixEpoch, accessedAt: null, specialModeBits: null, ownershipMatch: null, identity: null));

    /// <summary>Shares traversal and source loads for path inspection and version capture.</summary>
    internal async Task<IReadOnlyList<FilePathResolutionResult>> ResolvePathsAsync(
        IReadOnlyList<FilePathLookup> paths, FilePathInfoRequest request, FileSnapshotRequest snapshots,
        Func<FileTreeContentHandle, FileSnapshot> capture, Func<FileSnapshot> captureNullDevice,
        CancellationToken cancellationToken)
    {
        var captureFiles = snapshots == FileSnapshotRequest.Capture;
        var unloaded = new HashSet<string>(StringComparer.Ordinal);
        var resolved = ResolvePathLookups(paths, unloaded, cancellationToken);
        foreach (var (path, _) in resolved)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (FileDescriptor.DevNullPath.IsEqualToOrParentOf(path)
                || request == FilePathInfoRequest.KindOnly && path.IsRoot)
                continue;
            var delta = TryResolveDelta(path.Path, out var invalid);
            if (invalid || delta is DeltaFolder)
                continue;
            var sourcePath = path.Path;
            if (delta is DeltaFile file)
            {
                var content = GetContentSource(file);
                if (!captureFiles || GetStoredReadContent(content) != null || content.Kind != FileContentSourceKind.InitialPath)
                    continue;
                sourcePath = content.InitialPath;
            }
            if (!TryResolveLoadedSourceNode(sourcePath, out _))
                unloaded.Add(sourcePath);
        }
        if (unloaded.Count > 1 || captureFiles && unloaded.Count > 0)
        {
            try
            {
                await LoadSourcePathsAsync([.. unloaded], cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is PermissionDeniedException or MissingPathException or FileContentUnavailableException)
            {
                // A rejected batch must not prevent unrelated paths from resolving.
            }
        }

        var results = new FilePathResolutionResult[paths.Count];
        for (var i = 0; i < paths.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FileSnapshotResult? file = null;
            try
            {
                var (path, directories) = resolved[i];
                var traversalError = await CheckTraversalAsync(directories, nullDeviceIsFile: true, cancellationToken)
                    .ConfigureAwait(false);
                if (traversalError is null && FileDescriptor.DevNullPath.IsParentOf(path))
                    traversalError = new OperationError("Not a directory\n") { Kind = OperationErrorKind.NotDirectory };
                if (traversalError is { } error)
                {
                    results[i] = MissingOrFailed(error) with
                    {
                        File = captureFiles ? FileSnapshotResult.Failure(error) : null
                    };
                    continue;
                }

                var isNullDevice = path.Equals(FileDescriptor.DevNullPath);
                var info = isNullDevice
                    ? request == FilePathInfoRequest.KindOnly
                        ? FilePathInfo.FromKind(NullDeviceInfo.Kind) : NullDeviceInfo
                    : request == FilePathInfoRequest.KindOnly
                        ? FilePathInfo.FromKind(path.IsRoot ? FilePathKind.Directory
                            : await GetPathKindAsync(path.Path, cancellationToken).ConfigureAwait(false))
                        : await GetPathInfoAsync(path.Path, FileSizeRequest.KnownOnly, cancellationToken).ConfigureAwait(false);

                if (info.Kind == FilePathKind.Missing)
                {
                    // Canonical paths have no extra traversal checkpoints. Classify a missing
                    // result once for both inspection and capture, including blocked ancestors.
                    var missingError = await MissingPathErrorAsync(path.Path, "No such file or directory\n", cancellationToken)
                        .ConfigureAwait(false);
                    results[i] = MissingOrFailed(missingError) with
                    {
                        File = !captureFiles ? null : missingError.Kind == OperationErrorKind.NotFound
                            ? FileSnapshotResult.NotFile(FilePathKind.Missing) : FileSnapshotResult.Failure(missingError)
                    };
                    continue;
                }

                if (captureFiles)
                    file = await CaptureAsync(path, info.Kind, isNullDevice).ConfigureAwait(false);

                // Capture before exact-size I/O, so its failure cannot discard a selected version.
                if (request == FilePathInfoRequest.MetadataWithExactSize && info.HasMetadata && info.Metadata.Size == null)
                {
                    info = await GetPathInfoAsync(path.Path, FileSizeRequest.Exact, cancellationToken).ConfigureAwait(false);
                    // The tree gate keeps this version stable. Reuse its cached bytes when opening the snapshot.
                    if (file?.Snapshot != null && TryResolveLoadedSourceNode(path.Path, out var source)
                        && source is SourceFileNode { Content: { } materialized })
                        file = FileSnapshotResult.Success(capture(materialized));
                }
                results[i] = FilePathResolutionResult.Success(info) with { File = file };
            }
            catch (Exception exception) when (exception is PermissionDeniedException or MissingPathException or FileContentUnavailableException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var error = OperationError.FromException(exception);
                results[i] = FilePathResolutionResult.Failure(error) with
                {
                    File = file ?? (captureFiles ? FileSnapshotResult.Failure(error) : null)
                };
            }
        }
        return results;

        static FilePathResolutionResult MissingOrFailed(OperationError error) => error.Kind == OperationErrorKind.NotFound
            ? FilePathResolutionResult.Success(FilePathInfo.FromKind(FilePathKind.Missing))
            : FilePathResolutionResult.Failure(error);

        async ValueTask<FileSnapshotResult> CaptureAsync(ShellPath path, FilePathKind kind, bool isNullDevice)
        {
            try
            {
                if (isNullDevice)
                    return FileSnapshotResult.Success(captureNullDevice());
                if (kind != FilePathKind.File)
                    return FileSnapshotResult.NotFile(kind);
                var delta = TryResolveDelta(path.Path, out _);
                var content = await ResolveReadContentAsync(path.Path, delta as DeltaFile, cancellationToken).ConfigureAwait(false);
                return content is { } selected
                    ? FileSnapshotResult.Success(capture(selected))
                    : FileSnapshotResult.Failure(new OperationError("File content unavailable\n"));
            }
            catch (Exception exception) when (exception is PermissionDeniedException or MissingPathException or IOException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return FileSnapshotResult.Failure(OperationError.FromException(exception));
            }
        }
    }

    // Reserve before constructing an entry or its descriptor. Keep unused credit locally so
    // failed creation and repeated create/delete cycles do not call the governor per entry.
    private void PrepareDeltaEntry(string name)
    {
        var previous = _deltaMetadata.Bytes;
        _deltaMetadata.Grow(EstimateEntryBytes(name));
        _deltaMetadata.Resize(previous);
    }

    private void SetDeltaEntry(DeltaFolder parent, DeltaNode node)
    {
        if (parent.Children.TryGetValue(node.Name, out var previous))
        {
            if (ReferenceEquals(previous, node))
                return;
            ReleaseDeltaMetadata(previous);
        }
        _deltaMetadata.Grow(EstimateEntryBytes(node.Name));
        parent.Children[node.Name] = node;
        node.Parent = parent;
        _deltaMetadata.TrimExcess();
    }

    private void RemoveDeltaEntry(DeltaFolder parent, string name)
    {
        if (parent.Children.Remove(name, out var removed))
            ReleaseDeltaMetadata(removed);
        // Keep sparse dictionaries within the entry estimate when credit is reused elsewhere.
        const int MaximumCapacityPerEntry = 4;
        if (parent.Children.Count < parent.Children.EnsureCapacity(0) / MaximumCapacityPerEntry)
            parent.Children.TrimExcess();
        _deltaMetadata.TrimExcess();
    }

    private void ReleaseDeltaMetadata(DeltaNode node)
    {
        _deltaMetadata.Resize(_deltaMetadata.Bytes - Detach(node));

        static long Detach(DeltaNode current)
        {
            // A writer needs only its own file. Drop the path back to the removed
            // subtree, and keep the file charged until close or rename.
            var bytes = EstimateEntryBytes(current.Name);
            if (current is DeltaFile { HasOpenWriters: true } file)
            {
                file.Parent = null;
                file.DetachedMetadataBytes = bytes;
                return 0;
            }
            if (current is DeltaFolder folder)
                foreach (var child in folder.Children.Values)
                    bytes = checked(bytes + Detach(child));
            return bytes;
        }
    }

    private void ReleaseDetachedMetadata(DeltaFile file)
    {
        if (file.DetachedMetadataBytes == 0)
            return;
        _deltaMetadata.Resize(_deltaMetadata.Bytes - file.DetachedMetadataBytes);
        file.DetachedMetadataBytes = 0;
        _deltaMetadata.TrimExcess();
    }
}
