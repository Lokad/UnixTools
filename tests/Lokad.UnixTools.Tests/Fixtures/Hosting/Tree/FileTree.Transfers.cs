using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tree;

public sealed partial class FileTree
{
    /// <summary>
    /// Copies one existing file to an exact destination, requiring an existing parent directory.
    /// Rejects directory destinations and self-copy without changing the destination.
    /// </summary>
    /// <param name="sourcePath">The preserved source traversal and final-link policy.</param>
    /// <param name="destinationPath">The preserved exact destination traversal and final-link policy.</param>
    /// <param name="mode">Whether an existing destination may be replaced.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>Null on success; otherwise the expected validation failure.</returns>
    public ValueTask<FileTransferError?> CopyFileAsync(FilePathLookup sourcePath, FilePathLookup destinationPath,
        FileOverwriteMode mode, CancellationToken cancellationToken) =>
        TransferAsync(sourcePath.EntryPath, destinationPath.EntryPath, mode, TransferKind.Copy, cancellationToken);

    /// <summary>Renames one entry within the overlay, preserving its identity and buffered writers.</summary>
    /// <remarks>Final entries are renamed without following links. Validation and content preparation precede the synchronous namespace change.
    /// This is not a transaction against the backing provider or a change to close-time publication.</remarks>
    public ValueTask<FileTransferError?> RenameEntryAsync(FileEntryPath sourcePath, FileEntryPath destinationPath,
        FileOverwriteMode mode, CancellationToken cancellationToken) =>
        TransferAsync(sourcePath, destinationPath, mode, TransferKind.Rename, cancellationToken);

    private enum TransferKind { Copy, Rename }

    private async ValueTask<FileTransferError?> TransferAsync(FileEntryPath sourceLookup, FileEntryPath destinationLookup,
        FileOverwriteMode mode, TransferKind kind, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (mode is not (FileOverwriteMode.ReplaceExisting or FileOverwriteMode.RequireNewDestination))
            throw new ArgumentOutOfRangeException(nameof(mode));
        var destinationCreation = mode == FileOverwriteMode.RequireNewDestination
            ? FileCreationMode.CreateNew : FileCreationMode.OpenOrCreate;
        if (kind == TransferKind.Rename)
        {
            if (sourceLookup.HasFinalDotComponent || destinationLookup.HasFinalDotComponent)
                return new FileTransferError(new OperationError("Cannot rename '.' or '..' directory entries\n"),
                    sourceLookup.HasFinalDotComponent && destinationLookup.HasFinalDotComponent ? FileTransferOperand.Operation
                    : sourceLookup.HasFinalDotComponent ? FileTransferOperand.Source : FileTransferOperand.Destination);
        }
        var (source, sourceDirectories) = sourceLookup.ResolveWithoutSymbolicLinks();
        var (destination, destinationDirectories) = destinationLookup.ResolveWithoutSymbolicLinks();
        if (await CheckTraversalAsync(sourceDirectories, nullDeviceIsFile: false, cancellationToken)
                .ConfigureAwait(false) is { } sourceError)
            return new FileTransferError(sourceError, FileTransferOperand.Source);
        var sourcePath = source.Path;
        var destinationPath = destination.Path;

        var (sourceFound, deltaSource) = await TryResolveFileAsync(sourcePath, cancellationToken).ConfigureAwait(false);
        if (!sourceFound)
        {
            var (_, sourceNode, delta) = ResolveKnownEffectiveNode(sourcePath);
            if (delta is DeltaFolder || delta is null && sourceNode is SourceDirectoryNode)
            {
                if (kind == TransferKind.Rename && !source.IsRoot)
                {
                    (destination, destinationDirectories) = destinationLookup.ResolveDirectoryCreationWithoutSymbolicLinks();
                    if (await CheckTraversalAsync(destinationDirectories, nullDeviceIsFile: false, cancellationToken)
                            .ConfigureAwait(false) is { } directoryTraversalError)
                        return new FileTransferError(directoryTraversalError, FileTransferOperand.Destination);
                    return await RenameDirectoryAsync(source, destination, sourceDirectories, destinationDirectories, cancellationToken)
                        .ConfigureAwait(false);
                }
                return new FileTransferError(new OperationError("Is a directory\n") { Kind = OperationErrorKind.IsDirectory }, FileTransferOperand.Source);
            }
            return new FileTransferError(await MissingPathErrorAsync(sourcePath, "No such file or directory\n", cancellationToken)
                .ConfigureAwait(false), FileTransferOperand.Source);
        }

        if (await CheckTraversalAsync(destinationDirectories, nullDeviceIsFile: false, cancellationToken)
                .ConfigureAwait(false) is { } destinationTraversalError)
            return new FileTransferError(destinationTraversalError, FileTransferOperand.Destination);
        await LoadEntryParentAsync(destinationPath, loadKnownChildMetadata: true, cancellationToken).ConfigureAwait(false);
        var destinationError = ValidateFileDestination(out _);
        if (destinationError is { } failure)
            return new FileTransferError(failure.Error, FileTransferOperand.Destination);
        if (sourcePath == destinationPath)
            return new FileTransferError(new OperationError("Source and destination are the same file\n"), FileTransferOperand.Operation);

        if (kind == TransferKind.Rename)
        {
            await LoadEntryParentAsync(sourcePath, loadKnownChildMetadata: true, cancellationToken).ConfigureAwait(false);
            if (ValidateFileDeletion(sourcePath) is { } error)
                return new FileTransferError(error.Error, FileTransferOperand.Source);
        }

        // A move transfers the existing delta itself, including pending close-time writes.
        var sourceContent = kind == TransferKind.Rename && deltaSource != null
            ? GetContentSource(deltaSource)
            : await GetContentSourceAsync(sourcePath, deltaSource, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (sourceContent.Kind == FileContentSourceKind.None)
            return new FileTransferError(new OperationError("File content unavailable\n"), FileTransferOperand.Source);

        // Source loading can refresh shared ancestors. Revalidate after all asynchronous work.
        // Cached lookups cannot invalidate an earlier checkpoint by loading another provider response.
        if (await CheckTraversalAsync(sourceDirectories, nullDeviceIsFile: false, GetKnownKindAsync, cancellationToken)
                .ConfigureAwait(false) is { } finalSourceError)
            return new FileTransferError(finalSourceError, FileTransferOperand.Source);
        if (await CheckTraversalAsync(destinationDirectories, nullDeviceIsFile: false, GetKnownKindAsync, cancellationToken)
                .ConfigureAwait(false) is { } finalDestinationError)
            return new FileTransferError(finalDestinationError, FileTransferOperand.Destination);
        destinationError = ValidateFileDestination(out var initialExists);
        if (destinationError is { } finalFailure)
            return new FileTransferError(finalFailure.Error, FileTransferOperand.Destination);
        if (kind == TransferKind.Rename && ValidateFileDeletion(sourcePath) is { } removalError)
            return new FileTransferError(removalError.Error, FileTransferOperand.Source);
        cancellationToken.ThrowIfCancellationRequested();

        _ = TryGetParentAndLeaf(destinationPath, out var parentPath, out var leafName);
        IMemoryReservation? contentMemory = null;
        long pathMetadataBytes = 0;
        try
        {
            // Existing deltas already own their snapshots and initial-path storage.
            if (deltaSource == null)
                sourceContent = CaptureContent(sourceContent, MemoryBudget, out contentMemory, out pathMetadataBytes);
            var parentDelta = EnsureDeltaFolder(parentPath);
            if (kind == TransferKind.Copy)
            {
                var timestamp = DateTimeOffset.UtcNow;
                var target = GetOrCreateFile(parentDelta, leafName, initialExists, timestamp, timestamp, prepared: null);
                if (deltaSource is { ContentKind: FileContentSourceKind.Inline })
                    target.SetSharedInlineContent(deltaSource.GetInlineContent());
                else
                    target.SetContent(sourceContent);
            }
            else
            {
                // Keep destination credit live through deletion: trimming the source's metadata
                // must not introduce another admission point after its content has been removed.
                var destinationBytes = EstimateEntryBytes(leafName);
                _deltaMetadata.Grow(destinationBytes);
                var published = false;
                try
                {
                    TryResolveKnownSourceNode(sourcePath, out var initialSource);
                    if (deltaSource == null)
                    {
                        if (initialSource is not SourceFileNode sourceFile)
                            throw new InvalidOperationException("The prepared move source is not a file.");
                        deltaSource = new DeltaFile(leafName, sourceFile.ModifiedAt, sourceFile.StatusChangedAt, MemoryBudget)
                        {
                            IdentityToken = sourceFile.IdentityToken,
                            Permission = ResolvePermission(sourceFile.Permission)
                        };
                        deltaSource.SetContent(sourceContent);
                    }
                    DeleteEntryCore(sourcePath);
                    // Restoring only the source path must not create a second live file with this identity.
                    if (initialSource is SourceFileNode && ReferenceEquals(initialSource.IdentityToken, deltaSource.IdentityToken))
                        initialSource.IdentityToken = new object();
                    if (parentDelta.Children.TryGetValue(leafName, out var overwritten))
                        overwritten.Parent = null;
                    RemoveDeltaEntry(parentDelta, leafName);
                    // The destination entry is already charged, even for an open file.
                    ReleaseDetachedMetadata(deltaSource);
                    deltaSource.Name = leafName;
                    deltaSource.StatusChangedAt = DateTimeOffset.UtcNow;
                    deltaSource.Parent = parentDelta;
                    deltaSource.Change = initialExists ? DeltaChangeKind.Modified : DeltaChangeKind.Created;
                    parentDelta.Children[leafName] = deltaSource;
                    published = true;
                }
                finally
                {
                    if (!published)
                        _deltaMetadata.Resize(_deltaMetadata.Bytes - destinationBytes);
                }
            }
            // Published storage stays charged until this tree is disposed.
            contentMemory = null;
            pathMetadataBytes = 0;
            return null;
        }
        finally
        {
            contentMemory?.Dispose();
            ReleaseUnpublishedPath(pathMetadataBytes);
        }

        // Prepare a detached subtree, then publish it under the caller's tree access gate.
        async ValueTask<FileTransferError?> RenameDirectoryAsync(
            ShellPath source, ShellPath destination, IReadOnlyList<ShellPath> sourceDirectories,
            IReadOnlyList<ShellPath> destinationDirectories, CancellationToken cancellationToken)
        {
            if (source.IsEqualToOrParentOf(destination))
                return new FileTransferError(new OperationError("Cannot move a directory to itself or a subdirectory\n"), FileTransferOperand.Operation);

            await LoadEntryParentAsync(source.Path, loadKnownChildMetadata: true, cancellationToken).ConfigureAwait(false);
            await LoadEntryParentAsync(destination.Path, loadKnownChildMetadata: true, cancellationToken).ConfigureAwait(false);
            if (await GetKnownKindAsync(source.Path, cancellationToken).ConfigureAwait(false) != FilePathKind.Directory)
                return new FileTransferError(new OperationError("Source changed while preparing rename\n"), FileTransferOperand.Source);
            if (ValidateEntryRemoval(source.Path, allowDirectory: true) is { } removalError)
                return new FileTransferError(removalError.Error, FileTransferOperand.Source);
            if (ValidateDestination(destination.Path, destinationCreation, sourceIsDirectory: true,
                    requireWritableParent: true, out _) is { } destinationError)
                return new FileTransferError(destinationError.Error, FileTransferOperand.Destination);

            using var preparedMemory = new MemoryCapacity(MemoryBudget, 0);
            var contentMemory = MemoryBudget.CreateScope();
            var pathMetadataBytes = 0L;
            var destinationBytes = 0L;
            var admittedDestinationBytes = 0L;
            var published = false;
            try
            {
                var prepared = new List<PreparedEntryRename>();
                if (await PrepareAsync(source, destination).ConfigureAwait(false) is { } preparationError)
                    return new FileTransferError(preparationError, FileTransferOperand.Source);

                // Finish metadata loading before selecting content: a response for a lazy child
                // may re-advertise its siblings with fresh handles for the same inline bytes.
                for (var i = 0; i < prepared.Count; i++)
                {
                    var entry = prepared[i];
                    var current = CaptureState(entry.SourcePath);
                    if ((current with { Content = null }) != (entry.State with { Content = null }))
                        return new FileTransferError(new OperationError("Source changed while preparing rename\n"), FileTransferOperand.Source);
                    if (entry.State.Delta == null && entry.Node is DeltaFile file)
                    {
                        var content = await GetContentSourceAsync(entry.SourcePath.Path, null, cancellationToken).ConfigureAwait(false);
                        if (content.Kind == FileContentSourceKind.None)
                            return new FileTransferError(new OperationError("File content unavailable\n"), FileTransferOperand.Source);
                        content = CaptureContent(content, contentMemory, out _, out var pathBytes);
                        pathMetadataBytes += pathBytes;
                        file.SetContent(content);
                        prepared[i] = entry with { State = CaptureState(entry.SourcePath) };
                    }
                }

                // Provider loads can refresh shared ancestors. Validate the entire prepared subtree
                // against the final cache, without further I/O, before detaching any live node.
                if (await CheckTraversalAsync(sourceDirectories, false, GetKnownKindAsync, cancellationToken)
                        .ConfigureAwait(false) is { } sourceTraversalError)
                    return new FileTransferError(sourceTraversalError, FileTransferOperand.Source);
                if (await CheckTraversalAsync(destinationDirectories, false, GetKnownKindAsync, cancellationToken)
                        .ConfigureAwait(false) is { } destinationTraversalError)
                    return new FileTransferError(destinationTraversalError, FileTransferOperand.Destination);
                if (ValidateEntryRemoval(source.Path, allowDirectory: true) is { } finalRemovalError)
                    return new FileTransferError(finalRemovalError.Error, FileTransferOperand.Source);
                if (ValidateDestination(destination.Path, destinationCreation, sourceIsDirectory: true,
                        requireWritableParent: true, out _) is { } finalDestinationError)
                    return new FileTransferError(finalDestinationError.Error, FileTransferOperand.Destination);
                foreach (var entry in prepared)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (CaptureState(entry.SourcePath) != entry.State
                        || entry.Node is DeltaFolder && !GetKnownDirectoryChildren(entry.SourcePath.Path).SetEquals(entry.Children))
                        return new FileTransferError(new OperationError("Source changed while preparing rename\n"), FileTransferOperand.Source);
                }

                var folders = prepared.Where(entry => entry.Node is DeltaFolder)
                    .ToDictionary(entry => entry.DestinationPath, entry => (DeltaFolder)entry.Node);

                cancellationToken.ThrowIfCancellationRequested();
                // No cancellation or provider calls after this point. Reuse delta files so their
                // buffered writers continue publishing to the moved objects.
                _ = TryGetParentAndLeaf(destination.Path, out var parentPath, out var leafName);
                var destinationParent = EnsureDeltaFolder(parentPath);
                // Admit the entire destination before detaching the source. Publication has no admission points.
                _deltaMetadata.Grow(destinationBytes);
                admittedDestinationBytes = destinationBytes;
                DeleteEntryCore(source.Path);
                if (destinationParent.Children.TryGetValue(leafName, out var overwritten))
                    overwritten.Parent = null;
                RemoveDeltaEntry(destinationParent, leafName);
                var statusChangedAt = DateTimeOffset.UtcNow;
                foreach (var entry in prepared)
                {
                    var entryName = entry.DestinationPath.FileName;
                    var parent = entry.DestinationPath.Equals(destination) ? destinationParent
                        : folders[entry.DestinationPath.Parent ?? throw new InvalidOperationException("A renamed entry must have a parent.")];
                    var node = entry.Node;
                    if (node is DeltaFile moved)
                        ReleaseDetachedMetadata(moved);
                    node.Name = entryName;
                    node.StatusChangedAt = statusChangedAt;
                    node.Parent = parent;
                    node.Change = node is DeltaFile
                        && TryResolveKnownSourceNode(entry.DestinationPath.Path, out var initial) && initial is SourceFileNode
                        ? DeltaChangeKind.Modified : DeltaChangeKind.Created;
                    parent.Children[entryName] = node;
                    // Restoring source paths must not duplicate identities still live at the destination.
                    if (entry.State.Source is { } original && ReferenceEquals(original.IdentityToken, node.IdentityToken))
                        original.IdentityToken = new object();
                }
                published = true;
                return null;

                async ValueTask<OperationError?> PrepareAsync(ShellPath from, ShellPath to)
                {
                    var (_, sourceNode, delta) = await TryResolveLoadedEffectiveNodeAsync(from.Path, cancellationToken).ConfigureAwait(false);
                    if (delta == null && sourceNode is not { IsLoaded: true })
                        return new OperationError("No such file or directory\n") { Kind = OperationErrorKind.NotFound };
                    var isDirectory = delta is DeltaFolder || delta == null && sourceNode is SourceDirectoryNode;
                    // Include both path strings, the detached node, prepared record and collection/validation overhead.
                    const int PreparationOverheadBytes = 512;
                    preparedMemory.Grow(PreparationOverheadBytes + EstimateEntryBytes(to.FileName)
                        + (long)sizeof(char) * (from.Path.Length + to.Path.Length));
                    destinationBytes += EstimateEntryBytes(to.FileName);
                    // Retain the prepared child set and allow a second set during final validation.
                    const int ChildSetEntryBytes = 64;
                    if (isDirectory)
                        preparedMemory.Grow(2L * ChildSetEntryBytes
                            * ((sourceNode as SourceDirectoryNode)?.Children.Count ?? 0)
                            + 2L * ChildSetEntryBytes * ((delta as DeltaFolder)?.Children.Count ?? 0));
                    IReadOnlyCollection<string> children = isDirectory ? GetKnownDirectoryChildren(from.Path) : [];
                    DeltaNode node;
                    if (isDirectory)
                    {
                        if (sourceNode is { IsLoaded: false })
                            return new OperationError("Directory metadata unavailable\n");
                        var state = CaptureState(from);
                        if (state.Identity is not { } identity)
                            return new OperationError("Directory metadata unavailable\n");
                        node = new DeltaFolder(to.FileName, state.ModifiedAt, state.StatusChangedAt)
                        {
                            IdentityToken = identity,
                            Permission = state.Permission
                        };
                    }
                    else if (delta is DeltaFile file)
                        node = file;
                    else if (sourceNode is SourceFileNode sourceFile)
                    {
                        node = new DeltaFile(to.FileName, sourceFile.ModifiedAt, sourceFile.StatusChangedAt, MemoryBudget)
                        {
                            IdentityToken = sourceFile.IdentityToken,
                            Permission = sourceFile.Permission
                        };
                    }
                    else
                        return new OperationError("File metadata unavailable\n");
                    prepared.Add(new PreparedEntryRename(from, to, CaptureState(from), node, children));

                    if (isDirectory)
                    {
                        foreach (var child in children)
                        {
                            if (await PrepareAsync(from.Child(child), to.Child(child))
                                    .ConfigureAwait(false) is { } error)
                                return error;
                        }
                    }
                    return null;
                }

                RenameEntryState CaptureState(ShellPath path)
                {
                    var (_, initial, delta) = ResolveKnownEffectiveNode(path.Path);
                    return new RenameEntryState(initial, delta, initial?.IsLoaded ?? false,
                        delta?.IdentityToken ?? initial?.IdentityToken,
                        delta?.Permission ?? initial?.Permission ?? FileTreePermission.Default,
                        delta?.ModifiedAt ?? initial?.ModifiedAt ?? default,
                        delta != null ? delta.StatusChangedAt : initial?.StatusChangedAt,
                        delta == null ? (initial as SourceFileNode)?.Content : null);
                }
            }
            finally
            {
                if (!published)
                {
                    contentMemory.Dispose();
                    ReleaseUnpublishedPath(pathMetadataBytes);
                    _deltaMetadata.Resize(_deltaMetadata.Bytes - admittedDestinationBytes);
                }
            }
        }

        EntryValidationError? ValidateFileDestination(out bool initialFileExists)
            => ValidateDestination(destinationPath, destinationCreation, sourceIsDirectory: false,
                requireWritableParent: kind == TransferKind.Rename, out initialFileExists);
    }

    private Task<FilePathKind> GetKnownKindAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var (_, sourceNode, delta) = ResolveKnownEffectiveNode(path);
        return Task.FromResult(GetEffectivePathKind(sourceNode, delta));
    }

    private EntryValidationError? ValidateDestination(string path, FileCreationMode mode,
        bool sourceIsDirectory, bool requireWritableParent, out bool initialFileExists)
    {
        initialFileExists = false;
        if (!TryGetParentAndLeaf(path, out var parentPath, out var leafName))
            return mode == FileCreationMode.CreateNew
                ? new EntryValidationError(path, new OperationError("File exists\n") { Kind = OperationErrorKind.AlreadyExists })
                : new EntryValidationError(path, new OperationError("Is a directory\n") { Kind = OperationErrorKind.IsDirectory });
        var (found, parentSource, delta) = ResolveKnownEffectiveNode(parentPath);
        if (!found || !IsRoot(parentPath) && parentSource is { IsLoaded: false } && delta is not { Change: DeltaChangeKind.Created })
            return new EntryValidationError(path, new OperationError("No such file or directory\n") { Kind = OperationErrorKind.NotFound });
        if (delta is DeltaFile || delta is null && parentSource is not SourceDirectoryNode)
            return new EntryValidationError(parentPath, new OperationError("Not a directory\n") { Kind = OperationErrorKind.NotDirectory });

        // Include unchanged overlay folders: they can hold staged child edits.
        TryResolveDeltaNode(path, out var destinationDelta);
        var sourceDirectory = parentSource as SourceDirectoryNode;
        var sourceChild = sourceDirectory?.Children.GetValueOrDefault(leafName);
        var sourceExists = sourceChild != null
            && (sourceChild.IsLoaded || sourceDirectory?.PartialChildren?.ContainsKey(leafName) != true);
        initialFileExists = sourceExists && sourceChild is SourceFileNode;
        var destinationExists = destinationDelta is not { Change: DeltaChangeKind.Deleted }
            && (destinationDelta != null || sourceExists);
        if (destinationExists && mode == FileCreationMode.CreateNew)
            return new EntryValidationError(path, new OperationError("File exists\n") { Kind = OperationErrorKind.AlreadyExists });
        if (!destinationExists && mode == FileCreationMode.OpenExisting)
            return new EntryValidationError(path, new OperationError("No such file or directory\n") { Kind = OperationErrorKind.NotFound });
        var destinationIsDirectory = destinationDelta is DeltaFolder || destinationDelta is null && sourceChild is SourceDirectoryNode;
        if (destinationExists && destinationIsDirectory && !sourceIsDirectory)
            return new EntryValidationError(path, new OperationError("Is a directory\n") { Kind = OperationErrorKind.IsDirectory });
        if (destinationExists && !destinationIsDirectory && sourceIsDirectory)
            return new EntryValidationError(path, new OperationError("Not a directory\n") { Kind = OperationErrorKind.NotDirectory });
        if (destinationExists && destinationIsDirectory && sourceChild is { IsLoaded: false })
            return new EntryValidationError(path, new OperationError("Directory metadata unavailable\n"));
        if (destinationExists && destinationIsDirectory && GetKnownDirectoryChildren(path).Count != 0)
            return new EntryValidationError(path, new OperationError("Directory not empty\n") { Kind = OperationErrorKind.DirectoryNotEmpty });
        if (destinationExists && destinationDelta is null && sourceChild is { IsLoaded: false })
            return new EntryValidationError(path, new OperationError("File metadata unavailable\n"));

        var permission = destinationExists
            ? destinationDelta?.Permission ?? sourceChild?.Permission ?? FileTreePermission.Default
            : delta?.Permission ?? parentSource?.Permission ?? FileTreePermission.Default;
        if ((destinationExists || !IsRoot(parentPath)) && ResolvePermission(permission) != FileTreePermission.ReadWrite)
            return new EntryValidationError(destinationExists ? path : parentPath, new OperationError("Permission denied\n") { Kind = OperationErrorKind.PermissionDenied });
        // A move changes the destination namespace, unlike overwriting file content in place.
        if (requireWritableParent && !IsRoot(parentPath)
            && ResolvePermission(delta?.Permission ?? parentSource?.Permission ?? FileTreePermission.Default) != FileTreePermission.ReadWrite)
            return new EntryValidationError(parentPath, new OperationError("Permission denied\n") { Kind = OperationErrorKind.PermissionDenied });
        return null;
    }

    /// <summary>Enumerates the cached effective child set without provider calls.</summary>
    private IReadOnlySet<string> GetKnownDirectoryChildren(string path)
    {
        var (_, source, _) = ResolveKnownEffectiveNode(path);
        TryResolveDeltaNode(path, out var delta);
        return EnumerateDirectoryChildren(source as SourceDirectoryNode, delta as DeltaFolder)
            .Select(child => child.Name).ToHashSet(StringComparer.Ordinal);
    }

    private sealed record PreparedEntryRename(ShellPath SourcePath, ShellPath DestinationPath, RenameEntryState State,
        DeltaNode Node, IReadOnlyCollection<string> Children);

    private readonly record struct RenameEntryState(SourceNode? Source, DeltaNode? Delta, bool IsLoaded,
        object? Identity, FileTreePermission Permission, DateTimeOffset ModifiedAt, DateTimeOffset? StatusChangedAt, FileTreeContentHandle? Content);
}
