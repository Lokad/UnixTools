using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.ContentAddr;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tree;

namespace Lokad.UnixTools.Tree;

/// <summary>
/// Provides a mutable filesystem overlay on top of a lazy source-backed tree.
/// </summary>
/// <remarks>
/// The tree resolves source nodes through <see cref="IFileTreeSource"/> on demand. Mutations
/// remain stored as a separate delta overlay, and diffs enumerate only that overlay.
/// Callers must serialize tree operations and writable descriptor closes; descriptor I/O can
/// run concurrently on separate descriptors. BasicShellHost uses FileTreeAccess for this purpose.
/// </remarks>
public sealed partial class FileTree : IDisposable
{
    private readonly IFileTreeSource _source;
    private readonly DeltaFolder _deltaRoot;
    private readonly IStore _store;
    private readonly FileTreePermission _defaultPermission;
    private readonly object _identityScope = new();

    // Benchmark hosts can replace the payload of a truncating write while retaining
    // the same path resolution, write journal, descriptor lifetime and diff.
    internal Func<IFileDescriptor>? OpenTruncatedOutput { get; set; }

    /// <summary>
    /// Initializes a new instance of the <see cref="FileTree"/> class.
    /// </summary>
    /// <param name="source">The source tree used for lazy loading.</param>
    /// <param name="store">The content-addressable store to use for blob-backed files.</param>
    public FileTree(
        IFileTreeSource source,
        FileTreePermission defaultPermission,
        IStore store,
        IMemoryBudget memoryBudget)
        : this(
            source,
            DateTimeOffset.UnixEpoch,
            defaultPermission,
            store,
            memoryBudget)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="FileTree"/> class.
    /// </summary>
    /// <param name="source">The source tree used for lazy loading.</param>
    /// <param name="store">The content-addressable store to use for blob-backed files.</param>
    public FileTree(
        IFileTreeSource source,
        IStore store,
        IMemoryBudget memoryBudget)
        : this(
            source,
            DateTimeOffset.UnixEpoch,
            FileTreePermission.ReadWrite,
            store,
            memoryBudget)
    {
    }

    internal FileTree(
        IFileTreeSource source,
        DateTimeOffset rootModifiedAt,
        IStore store,
        IMemoryBudget memoryBudget)
        : this(
            source,
            rootModifiedAt,
            FileTreePermission.ReadWrite,
            store,
            memoryBudget)
    {
    }

    internal FileTree(
        IFileTreeSource source,
        DateTimeOffset rootModifiedAt,
        FileTreePermission defaultPermission,
        IStore store,
        IMemoryBudget memoryBudget)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _store = store;
        _memory = memoryBudget.CreateScope();
        _sourceMetadata = new MemoryCapacity(_memory, 0);
        _deltaMetadata = new MemoryCapacity(_memory, 0);
        _defaultPermission = defaultPermission;
        _sourceRootNode.StatusChangedAt = null;
        _sourceRootNode.ModifiedAt = rootModifiedAt;
        _sourceRootNode.Permission = FileTreePermission.Default;
        _deltaRoot = new DeltaFolder(string.Empty, rootModifiedAt, null)
        {
            Change = DeltaChangeKind.None,
            Permission = FileTreePermission.Default,
            IdentityToken = _sourceRootNode.IdentityToken
        };
        Access = new FileTreeAccess(this);
    }

    /// <summary>
    ///     Gets the content-addressable store backing this file tree.
    /// </summary>
    public IStore Store => _store;

    private readonly IMemoryScope _memory;
    private readonly MemoryCapacity _sourceMetadata;
    private readonly MemoryCapacity _deltaMetadata;

    /// <summary>The ownership scope for this tree's cached metadata, contents and snapshots.</summary>
    public IMemoryBudget MemoryBudget => _memory;

    /// <summary>Releases accounting after all hosts, descriptors, snapshots and diffs are discarded.</summary>
    /// <remarks>Stop all tree users first. Inline contents must not outlive this tree.</remarks>
    public void Dispose() => _memory.Dispose();

    internal FileTreeAccess Access { get; }

    /// <summary>
    /// Adds a source-path hint without loading contents.
    /// </summary>
    public void AddPathHint(string path, bool isFile = true)
    {
        AddSourcePathHint(path, isFile);
    }

    /// <summary>
    /// Adds multiple source-path hints without loading contents.
    /// </summary>
    public void AddPathHints(IEnumerable<(string Path, bool IsFile)> hints)
    {
        ArgumentNullException.ThrowIfNull(hints);
        foreach (var (path, isFile) in hints)
        {
            AddSourcePathHint(path, isFile);
        }
    }

    /// <summary>
    /// Opens a file with the requested mode.
    /// </summary>
    /// <remarks>
    /// The open is asynchronous per SPEC.md because initial content may be provided by async stream sources.
    /// </remarks>
    /// <param name="path">The absolute path to open.</param>
    /// <param name="mode">The file open mode.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    public async Task<IFileDescriptor?> OpenFileAsync(
        string path,
        FileOpenMode mode,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PathUtilities.EnsureAbsolutePath(path);

        if (IsRoot(path))
            return null;

        if (mode == FileOpenMode.Read)
        {
            var (found, delta) = await TryResolveFileAsync(path, cancellationToken).ConfigureAwait(false);
            var content = found ? await ResolveReadContentAsync(path, delta, cancellationToken).ConfigureAwait(false) : null;
            return content is { } read
                ? await read.TryOpenDescriptorAsync(_store, MemoryBudget, FileReadOpenMode.Deferred, cancellationToken).ConfigureAwait(false)
                : null;
        }

        if (mode is not (FileOpenMode.WriteTruncate or FileOpenMode.WriteAppend or FileOpenMode.ReadWrite))
            return null;
        var (descriptor, error) = await TryOpenWritableFileAsync(path, mode.ToWritable(), FileCreationMode.OpenOrCreate,
                forceBlobContent: false, cancellationToken)
            .ConfigureAwait(false);
        if (error is { Kind: OperationErrorKind.NotFound } missing)
            throw new MissingPathException(missing.MessageWithoutTerminator);
        if (error is { Kind: OperationErrorKind.PermissionDenied } denied)
            throw new PermissionDeniedException(denied.MessageWithoutTerminator);
        return descriptor;
    }

    /// <summary>
    /// Gets the current content source for a file path.
    /// </summary>
    /// <param name="path">The absolute path to inspect.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    public async Task<FileContentSource> GetFileContentAsync(
        string path,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PathUtilities.EnsureAbsolutePath(path);

        if (IsRoot(path))
            return FileContentSource.None;

        var (resolvedFile, deltaFile) = await TryResolveFileAsync(path, cancellationToken).ConfigureAwait(false);
        return resolvedFile
            ? await GetContentSourceAsync(path, deltaFile, cancellationToken).ConfigureAwait(false)
            : FileContentSource.None;
    }

    /// <summary>
    /// Lists entries under a directory path.
    /// </summary>
    /// <param name="path">The absolute directory path.</param>
    /// <param name="cancellationToken"> Cancellation token. </param>
    public async ValueTask<DirectoryListingResult> ListDirectoryAsync(string path, CancellationToken cancellationToken)
        => (await ListDirectoryWithSourceAsync(path, DirectoryMetadataRequest.None, capture: null,
            describeNullDevice: false, cancellationToken).ConfigureAwait(false)).Listing;

    /// <summary>Returns the listing and its resolved source state together, after all listing-related loading.</summary>
    private async ValueTask<(SourceNode? Source, DirectoryListingResult Listing)> ListDirectoryWithSourceAsync(
        string path, DirectoryMetadataRequest metadataRequest,
        Func<FileTreeContentHandle, FileSnapshot>? capture, bool describeNullDevice, CancellationToken cancellationToken)
    {
        PathUtilities.EnsureAbsolutePath(path);
        cancellationToken.ThrowIfCancellationRequested();

        var (found, source, delta) = await TryResolveLoadedEffectiveNodeAsync(path, cancellationToken).ConfigureAwait(false);
        if (!found || source is { IsLoaded: false } && delta is not { Change: DeltaChangeKind.Created })
            return (source, DirectoryListingResult.Failure(
                await MissingPathErrorAsync(path, "No such file or directory\n", cancellationToken).ConfigureAwait(false)));
        if (delta is DeltaFile || delta is null && source is not SourceDirectoryNode)
            return (source, DirectoryListingResult.Failure(new OperationError("Not a directory\n") { Kind = OperationErrorKind.NotDirectory }));

        var sourceDirectory = source as SourceDirectoryNode;
        // Unchanged delta folders still contain child edits to merge with the source.
        var deltaFolder = TryResolveDeltaNode(path, out var childEdits) ? childEdits as DeltaFolder : null;

        var entries = new List<DirectoryEntry>();
        List<FileMetadata?>? metadata = metadataRequest == DirectoryMetadataRequest.Available ? [] : null;
        foreach (var (name, childSource, childDelta) in EnumerateDirectoryChildren(sourceDirectory, deltaFolder))
        {
            // Shell listings describe the virtual device; raw tree operations retain the backing entry.
            if (describeNullDevice && path == "/dev" && name == "null")
            {
                entries.Add(new DirectoryEntry(name, NullDeviceInfo.Kind));
                metadata?.Add(NullDeviceInfo.Metadata);
                continue;
            }
            entries.Add(CreateEntry(name, childDelta is DeltaFolder || childDelta == null && childSource is SourceDirectoryNode,
                childDelta as DeltaFile, childSource as SourceFileNode));
            metadata?.Add(GetAvailableMetadata(childSource, childDelta));
        }

        return (source, metadata == null
            ? DirectoryListingResult.Success(entries) : DirectoryListingResult.Success(entries, metadata));

        FileMetadata? GetAvailableMetadata(SourceNode? childSource, DeltaNode? childDelta)
        {
            if (GetEntryDelta(childDelta) is { } changed)
                return GetDeltaMetadata(changed);
            return childSource switch
            {
                SourceDirectoryNode { IsLoaded: true } directory => GetSourceMetadata(directory, 0),
                // An unchanged overlay folder can outlive its source directory; do not supply file metadata for it.
                SourceFileNode { IsLoaded: true, Content: { } content } file when childDelta == null =>
                    GetSourceMetadata(file, content.Size),
                _ => null
            };
        }

        DirectoryEntry CreateEntry(string name, bool isDirectory, DeltaFile? file, SourceFileNode? sourceFile)
        {
            var entry = new DirectoryEntry(name, isDirectory ? FilePathKind.Directory : FilePathKind.File);
            if (isDirectory || capture == null)
                return entry;
            var content = file != null ? GetStoredReadContent(GetContentSource(file)) : sourceFile?.Content;
            return content is { } selected ? entry with { Snapshot = capture(selected) } : entry;
        }
    }

    private static IEnumerable<(string Name, SourceNode? Source, DeltaNode? Delta)> EnumerateDirectoryChildren(
        SourceDirectoryNode? source, DeltaFolder? delta)
    {
        if (source != null)
        {
            foreach (var (name, child) in source.Children)
            {
                var change = delta?.Children.GetValueOrDefault(name);
                if (change is not { Change: DeltaChangeKind.Deleted })
                    yield return (name, GetEntryDelta(change) == null ? child : null, change);
            }
        }
        if (delta != null)
        {
            foreach (var child in delta.Children.Values)
            {
                if (child.Change != DeltaChangeKind.Deleted && source?.Children.ContainsKey(child.Name) != true)
                    yield return (child.Name, null, child);
            }
        }
    }

    /// <summary>
    /// Gets metadata for a path.
    /// </summary>
    /// <param name="path">The absolute path to inspect.</param>
    /// <param name="sizeRequest">Whether content may be retrieved to resolve an unknown size.</param>
    /// <param name="cancellationToken"> Cancellation token. </param>
    public async ValueTask<FileMetadata> GetFileMetadataAsync(string path, FileSizeRequest sizeRequest, CancellationToken cancellationToken)
    {
        var pathInfo = await GetPathInfoAsync(path, sizeRequest, cancellationToken).ConfigureAwait(false);
        return pathInfo.Kind == FilePathKind.Missing
            ? new FileMetadata(0, default, FileAccessRights.Read | FileAccessRights.Write | FileAccessRights.Execute, statusChangedAt: null, accessedAt: null, specialModeBits: null, ownershipMatch: null, identity: null)
            : pathInfo.Metadata;
    }

    /// <summary>
    /// Gets the effective permission for a path when it exists.
    /// </summary>
    public async ValueTask<(bool Found, FileTreePermission Permission)> TryGetPermissionAsync(string path, CancellationToken cancellationToken)
    {
        PathUtilities.EnsureAbsolutePath(path);

        if (IsRoot(path))
        {
            return (true, ResolvePermission(_sourceRootNode.Permission));
        }

        var (hasEffectiveNode, sourceNode, deltaNode) = await TryResolveLoadedEffectiveNodeAsync(path, cancellationToken)
            .ConfigureAwait(false);

        if (!hasEffectiveNode)
            return (false, default);

        if (deltaNode is { Change: DeltaChangeKind.Deleted })
            return (false, default);

        if (deltaNode != null)
            return (true, ResolvePermission(deltaNode.Permission));

        if (sourceNode != null)
            return (true, ResolvePermission(sourceNode.Permission));

        return (false, default);
    }

    /// <summary>
    /// Creates a directory and any missing ancestors at the provided path.
    /// </summary>
    /// <param name="path">The absolute directory path to create.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <param name="modifiedAt">The last modification time to record, or null to use now.</param>
    public async ValueTask<bool> CreateDirectoryAsync(string path, CancellationToken cancellationToken, DateTimeOffset? modifiedAt = null)
    {
        PathUtilities.EnsureAbsolutePath(path);

        if (IsRoot(path))
            return false;

        var pathInfo = await GetPathKindAsync(path, cancellationToken).ConfigureAwait(false);
        if (pathInfo != FilePathKind.Missing)
            return false;

        if (!TryGetParentAndLeaf(path, out var parentPath, out var leafName))
            return false;

        if (!await EnsureDirectoryPathExistsAsync(parentPath, cancellationToken).ConfigureAwait(false))
            return false;

        await EnsureParentWritableAsync(parentPath, cancellationToken).ConfigureAwait(false);

        CreateDirectoryCore(parentPath, leafName, modifiedAt ?? DateTimeOffset.UtcNow);
        return true;
    }

    /// <summary>Creates one directory for shell hosts, under the caller's tree access gate.</summary>
    internal async ValueTask<DirectoryCreationResult> CreateSingleDirectoryAsync(string path, CancellationToken cancellationToken)
    {
        PathUtilities.EnsureAbsolutePath(path);
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryGetParentAndLeaf(path, out var parentPath, out var leafName))
            return new DirectoryCreationResult.AlreadyExistsAsDirectory();

        // Overlay entries cannot be replaced without losing staged changes. Unchanged
        // folders only hold child edits; their actual kind still comes from the source.
        TryResolveDeltaNode(path, out var destinationDelta);
        if (destinationDelta is { Change: not DeltaChangeKind.Deleted })
        {
            var isDirectory = destinationDelta.Change == DeltaChangeKind.None
                ? await GetPathKindAsync(path, cancellationToken).ConfigureAwait(false) == FilePathKind.Directory
                : destinationDelta is DeltaFolder;
            return ExistingEntry(isDirectory);
        }

        var parent = await TryResolveEffectiveNodeAsync(parentPath, cancellationToken).ConfigureAwait(false);
        // Resolve a known destination before loading its parent so existing entries do not
        // load unrelated ancestors. Hints can also arrive after the parent was loaded.
        if (parent.SourceNode is SourceDirectoryNode parentDirectory
            && (parentDirectory.Children.TryGetValue(leafName, out var knownChild) && knownChild.IsLoaded
                || parentDirectory.PartialChildren?.ContainsKey(leafName) == true))
        {
            var destination = await TryResolveLoadedEffectiveNodeAsync(path, cancellationToken).ConfigureAwait(false);
            if (destinationDelta is not { Change: DeltaChangeKind.Deleted } && destination.SourceNode is { IsLoaded: true })
                return ExistingEntry(destination.SourceNode is SourceDirectoryNode);
        }
        // Loading a hinted child may also update its ancestors, so resolve the parent again.
        parent = await TryResolveLoadedEffectiveNodeAsync(parentPath, cancellationToken).ConfigureAwait(false);

        var (found, source, delta) = parent;
        if (!found || !IsRoot(parentPath) && source is { IsLoaded: false } && delta is not { Change: DeltaChangeKind.Created })
            return new DirectoryCreationResult.Failed(await MissingPathErrorAsync(parentPath,
                "No such file or directory\n", cancellationToken).ConfigureAwait(false));
        if (delta is DeltaFile || delta is null && source is not SourceDirectoryNode)
            return new DirectoryCreationResult.Failed(new OperationError("Not a directory\n") { Kind = OperationErrorKind.NotDirectory });

        // The loaded parent supplies the child set. Do not load more source state between
        // checking the destination, checking permissions, and recording the creation.
        if (destinationDelta is not { Change: DeltaChangeKind.Deleted }
            && source is SourceDirectoryNode directory
            && directory.Children.TryGetValue(leafName, out var child)
            && (child.IsLoaded || directory.PartialChildren?.ContainsKey(leafName) != true))
            return ExistingEntry(child is SourceDirectoryNode);
        if (!IsRoot(parentPath)
            && ResolvePermission(delta?.Permission ?? source?.Permission ?? FileTreePermission.Default) != FileTreePermission.ReadWrite)
            return new DirectoryCreationResult.Failed(new OperationError("Permission denied\n") { Kind = OperationErrorKind.PermissionDenied });

        cancellationToken.ThrowIfCancellationRequested();
        CreateDirectoryCore(parentPath, leafName, DateTimeOffset.UtcNow);
        return new DirectoryCreationResult.Created();

        static DirectoryCreationResult ExistingEntry(bool isDirectory) => isDirectory
            ? new DirectoryCreationResult.AlreadyExistsAsDirectory()
            : new DirectoryCreationResult.Failed(new OperationError("File exists\n") { Kind = OperationErrorKind.AlreadyExists });
    }

    private void CreateDirectoryCore(string parentPath, string leafName, DateTimeOffset modifiedAt)
    {
        var parentDelta = EnsureDeltaFolder(parentPath);
        PrepareDeltaEntry(leafName);
        var created = new DeltaFolder(leafName, modifiedAt, DateTimeOffset.UtcNow)
        {
            Change = DeltaChangeKind.Created,
            Permission = FileTreePermission.ReadWrite,
            Parent = parentDelta
        };
        // A new directory owns its complete child set, including when it reuses a deleted path.
        SetDeltaEntry(parentDelta, created);
    }
    /// <summary>
    /// Deletes a directory and its descendants from the overlay at the provided path.
    /// </summary>
    /// <param name="path">The absolute directory path to delete.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    public async ValueTask<bool> DeleteDirectoryAsync(string path, CancellationToken cancellationToken)
    {
        PathUtilities.EnsureAbsolutePath(path);

        if (IsRoot(path))
            return false;

        var (found, parentPath, leafName) = await TryGetExistingParentDirectoryAsync(path, cancellationToken).ConfigureAwait(false);
        if (!found)
            return false;

        await EnsurePathWritableAsync(path, cancellationToken).ConfigureAwait(false);
        await EnsureParentWritableAsync(parentPath, cancellationToken).ConfigureAwait(false);

        var sourceNode = await TryResolveSourceNodeAsync(path, cancellationToken).ConfigureAwait(false);
        return DeleteDirectoryCore(parentPath, leafName, sourceNode, preserveChildDeletions: false);
    }

    /// <summary>Deletes one empty directory for shell hosts, under the caller's tree access gate.</summary>
    internal async ValueTask<OperationError?> DeleteEmptyDirectoryAsync(string path, CancellationToken cancellationToken)
    {
        PathUtilities.EnsureAbsolutePath(path);
        cancellationToken.ThrowIfCancellationRequested();
        if (IsRoot(path))
            return new OperationError("Cannot delete the root directory\n") { Kind = OperationErrorKind.PermissionDenied };

        // Load the parent before checking the target: loading may contribute additional descendants.
        var (foundParent, parentPath, leafName) = await TryGetExistingParentDirectoryAsync(path, cancellationToken)
            .ConfigureAwait(false);
        if (!foundParent)
            return await MissingPathErrorAsync(path, "No such file or directory\n", cancellationToken).ConfigureAwait(false);

        var (found, source, delta) = await TryResolveLoadedEffectiveNodeAsync(path, cancellationToken).ConfigureAwait(false);
        if (!found || source is { IsLoaded: false } && delta is not { Change: DeltaChangeKind.Created })
            return await MissingPathErrorAsync(path, "No such file or directory\n", cancellationToken).ConfigureAwait(false);
        if (delta is DeltaFile || delta is null && source is not SourceDirectoryNode)
            return new OperationError("Not a directory\n") { Kind = OperationErrorKind.NotDirectory };

        if (ValidateEntryRemoval(path, allowDirectory: true) is { } removalError)
            return removalError.Error;
        var listing = await ListDirectoryWithSourceAsync(path, DirectoryMetadataRequest.None, capture: null,
            describeNullDevice: false, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (listing.Listing.Error is { } error)
            return error;
        if (listing.Listing.Entries.Count != 0)
            return new OperationError("Directory not empty\n") { Kind = OperationErrorKind.DirectoryNotEmpty };

        return DeleteDirectoryCore(parentPath, leafName, listing.Source, preserveChildDeletions: true)
            ? null
            : new OperationError("Operation failed.\n");
    }

    // Use already resolved source state so no lazy loading can occur between the emptiness check and deletion.
    private bool DeleteDirectoryCore(string parentPath, string leafName, SourceNode? sourceNode, bool preserveChildDeletions)
    {
        var parentDelta = EnsureDeltaFolder(parentPath);
        var name = leafName;
        // A replacement directory hides its backing entry, but deleting it must keep that entry hidden.
        var (_, parentSource, _) = ResolveKnownEffectiveNode(parentPath);
        sourceNode ??= (parentSource as SourceDirectoryNode)?.Children.GetValueOrDefault(leafName);

        if (parentDelta.Children.TryGetValue(name, out var existing))
        {
            if (existing is not DeltaFolder folder)
                return false;

            if (folder.Change == DeltaChangeKind.Created
                && sourceNode == null)
            {
                RemoveDeltaEntry(parentDelta, name);
                return true;
            }

            folder.Change = DeltaChangeKind.Deleted;
            // An empty effective directory can still carry deletions of backing-source children.
            // Recursive deletion, unlike empty-only removal, must discard any live staged children.
            if (!preserveChildDeletions)
            {
                foreach (var child in folder.Children.Values)
                    ReleaseDeltaMetadata(child);
                folder.Children.Clear();
                folder.Children.TrimExcess();
                _deltaMetadata.TrimExcess();
            }
            return true;
        }

        if (sourceNode is SourceDirectoryNode sourceDirectory)
        {
            PrepareDeltaEntry(name);
            var deleted = new DeltaFolder(name, sourceDirectory.ModifiedAt, sourceDirectory.StatusChangedAt)
            {
                Change = DeltaChangeKind.Deleted,
                Permission = ResolvePermission(sourceDirectory.Permission)
            };
            SetDeltaEntry(parentDelta, deleted);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Deletes one existing file without retrieving its contents or revealing an older source entry.
    /// </summary>
    /// <param name="path">The absolute file path to delete.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>Null on success; otherwise diagnostic detail without a path prefix, without changing the overlay.</returns>
    public async ValueTask<OperationError?> DeleteFileAsync(string path, CancellationToken cancellationToken)
    {
        PathUtilities.EnsureAbsolutePath(path);
        cancellationToken.ThrowIfCancellationRequested();
        await LoadEntryParentAsync(path, loadKnownChildMetadata: true, cancellationToken).ConfigureAwait(false);
        var error = ValidateFileDeletion(path)?.Error;
        if (error is { Kind: OperationErrorKind.NotFound } missing)
            return await MissingPathErrorAsync(path, missing.Message, cancellationToken).ConfigureAwait(false);
        if (error != null)
            return error;

        cancellationToken.ThrowIfCancellationRequested();
        DeleteEntryCore(path);
        return null;
    }

    /// <summary>Loads parent metadata and resolves hints, optionally loading known child metadata.</summary>
    private async ValueTask LoadEntryParentAsync(string path, bool loadKnownChildMetadata, CancellationToken cancellationToken)
    {
        if (!TryGetParentAndLeaf(path, out var parentPath, out var leafName))
            return;

        if (IsRoot(parentPath))
            await EnsureSourcePathLoadedAsync(parentPath, cancellationToken).ConfigureAwait(false);
        var parent = await TryResolveLoadedEffectiveNodeAsync(parentPath, cancellationToken).ConfigureAwait(false);
        // Hints need resolution to establish existence. An advertised child already occupies
        // its name; exclusive creation can reject it without loading its metadata.
        // Any child load can update ancestors, so finish loading before validation.
        if (parent.SourceNode is SourceDirectoryNode parentSource
            && (parentSource.PartialChildren?.ContainsKey(leafName) == true
                || loadKnownChildMetadata && parentSource.Children.GetValueOrDefault(leafName) is { IsLoaded: false }))
        {
            await TryResolveLoadedEffectiveNodeAsync(path, cancellationToken).ConfigureAwait(false);
        }
    }

    private EntryValidationError? ValidateFileDeletion(string path) => ValidateEntryRemoval(path, allowDirectory: false);

    private EntryValidationError? ValidateEntryRemoval(string path, bool allowDirectory)
    {
        if (!TryGetParentAndLeaf(path, out var parentPath, out var leafName))
            return new EntryValidationError(path, new OperationError("Is a directory\n") { Kind = OperationErrorKind.IsDirectory });
        var (found, source, delta) = ResolveKnownEffectiveNode(parentPath);
        if (!found || !IsRoot(parentPath) && source is { IsLoaded: false } && delta is not { Change: DeltaChangeKind.Created })
            return new EntryValidationError(path, new OperationError("No such file or directory\n") { Kind = OperationErrorKind.NotFound });
        if (delta is DeltaFile || delta is null && source is not SourceDirectoryNode)
            return new EntryValidationError(parentPath, new OperationError("Not a directory\n") { Kind = OperationErrorKind.NotDirectory });

        // Include unchanged folder containers so staged children cannot be mistaken for a file.
        TryResolveDeltaNode(path, out var targetDelta);
        var sourceChild = (source as SourceDirectoryNode)?.Children.GetValueOrDefault(leafName);
        if (targetDelta is { Change: DeltaChangeKind.Deleted })
            return new EntryValidationError(path, new OperationError("No such file or directory\n") { Kind = OperationErrorKind.NotFound });
        var isDirectory = targetDelta is DeltaFolder || targetDelta is null && sourceChild is SourceDirectoryNode;
        if (isDirectory && !allowDirectory)
            return new EntryValidationError(path, new OperationError("Is a directory\n") { Kind = OperationErrorKind.IsDirectory });
        if (!isDirectory && targetDelta is not DeltaFile && sourceChild is not SourceFileNode { IsLoaded: true, Content: not null })
            return new EntryValidationError(path, new OperationError("No such file or directory\n") { Kind = OperationErrorKind.NotFound });

        var permission = ResolvePermission(GetEntryDelta(targetDelta)?.Permission ?? sourceChild?.Permission ?? FileTreePermission.Default);
        if (permission != FileTreePermission.ReadWrite)
            return new EntryValidationError(path, new OperationError("Permission denied\n") { Kind = OperationErrorKind.PermissionDenied });
        if (!IsRoot(parentPath)
            && ResolvePermission(delta?.Permission ?? source?.Permission ?? FileTreePermission.Default) != FileTreePermission.ReadWrite)
            return new EntryValidationError(parentPath, new OperationError("Permission denied\n") { Kind = OperationErrorKind.PermissionDenied });
        return null;
    }

    /// <summary>Commits an already validated removal without I/O or cancellation points.</summary>
    private void DeleteEntryCore(string path)
    {
        _ = TryGetParentAndLeaf(path, out var parentPath, out var leafName);
        var (_, source, _) = ResolveKnownEffectiveNode(parentPath);
        TryResolveDeltaNode(path, out var targetDelta);
        var sourceChild = (source as SourceDirectoryNode)?.Children.GetValueOrDefault(leafName);
        var parentDelta = EnsureDeltaFolder(parentPath);
        if (sourceChild == null)
        {
            RemoveDeltaEntry(parentDelta, leafName);
        }
        else
        {
            // A staged file can cover a source directory. Preserve that directory's deletion
            // in both the overlay and its replayable diff, instead of removing the overlay entry.
            PrepareDeltaEntry(leafName);
            DeltaNode deleted = sourceChild is SourceDirectoryNode
                ? new DeltaFolder(leafName, sourceChild.ModifiedAt, sourceChild.StatusChangedAt)
                : new DeltaFile(leafName, sourceChild.ModifiedAt, sourceChild.StatusChangedAt, MemoryBudget);
            deleted.Change = DeltaChangeKind.Deleted;
            deleted.Permission = ResolvePermission(targetDelta?.Permission ?? sourceChild.Permission);
            SetDeltaEntry(parentDelta, deleted);
        }
    }

    /// <summary>Classifies failed lookup using effective ancestors without re-entering the host's tree gate.</summary>
    private Task<OperationError> MissingPathErrorAsync(string path, string message, CancellationToken cancellationToken) =>
        MissingPathErrorAsync(path, message, (ancestor, token) => GetPathKindAsync(ancestor, token).AsTask(), cancellationToken);

    private static async Task<OperationError> MissingPathErrorAsync(string path, string message,
        Func<string, CancellationToken, Task<FilePathKind>> getKind, CancellationToken cancellationToken)
    {
        var kind = await PathResolution.ClassifyMissingPathAsync(path,
            static ancestor => TryGetParentAndLeaf(ancestor, out var parent, out _) ? parent : null,
            getKind, cancellationToken).ConfigureAwait(false);
        return new OperationError(kind == OperationErrorKind.NotDirectory ? "Not a directory\n" : message) { Kind = kind };
    }

    /// <summary>
    /// Removes the local deltas rooted at <paramref name="paths"/>, revealing the source-backed state again.
    /// </summary>
    /// <remarks>
    /// This validates every path before updating the in-memory overlay, and does not mutate the source tree.
    /// </remarks>
    /// <param name="paths">Absolute paths whose local changes should be removed.</param>
    /// <returns>True when all requested local deltas were found and removed.</returns>
    public bool RestorePaths(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0)
            return false;

        var deltaNodes = new HashSet<DeltaNode>();
        foreach (var path in paths)
        {
            PathUtilities.EnsureAbsolutePath(path);
            if (IsRoot(path) || !TryResolveDeltaNode(path, out var deltaNode))
                return false;

            deltaNodes.Add(deltaNode);
        }

        // Find roots before detaching anything. An open descendant may lose its
        // parent pointer when a preceding ancestor is removed.
        deltaNodes.RemoveWhere(node =>
        {
            for (var ancestor = node.Parent; ancestor != null; ancestor = ancestor.Parent)
                if (deltaNodes.Contains(ancestor))
                    return true;
            return false;
        });
        foreach (var deltaNode in deltaNodes)
        {
            var parent = deltaNode.Parent
                ?? throw new InvalidOperationException($"Validated delta node '{deltaNode.Name}' has no parent.");
            RemoveDeltaEntry(parent, deltaNode.Name);
        }

        return true;
    }

    /// <summary>
    /// Sets file content and metadata, capturing inline bytes into this tree's scope.
    /// </summary>
    /// <param name="path">The absolute destination file path.</param>
    /// <param name="contentSource">The content source to apply.</param>
    /// <param name="modifiedAt">Optional modification timestamp override.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    public async ValueTask<bool> SetFileContentAsync(
        string path,
        FileContentSource contentSource,
        DateTimeOffset? modifiedAt,
        CancellationToken cancellationToken)
    {
        PathUtilities.EnsureAbsolutePath(path);

        if (IsRoot(path))
            return false;

        if (!TryGetParentAndLeaf(path, out var parentPath, out var leafName))
            return false;

        // Admission must precede creating parents or replacing an existing directory/file.
        cancellationToken.ThrowIfCancellationRequested();
        contentSource = CaptureContent(contentSource, MemoryBudget, out var contentMemory, out var pathMetadataBytes);
        try
        {
            var pathInfo = await GetPathKindAsync(path, cancellationToken).ConfigureAwait(false);
            if (pathInfo == FilePathKind.Directory)
            {
                if (IsRoot(parentPath))
                    await EnsurePathWritableAsync(path, cancellationToken).ConfigureAwait(false);
                else
                    await EnsureParentWritableAsync(parentPath, cancellationToken).ConfigureAwait(false);

                var sourceNode = await TryResolveSourceNodeAsync(path, cancellationToken).ConfigureAwait(false);
                if (!DeleteDirectoryCore(parentPath, leafName, sourceNode, preserveChildDeletions: false))
                    return false;
            }

            if (!await EnsureDirectoryPathExistsAsync(parentPath, cancellationToken).ConfigureAwait(false))
                return false;

            var pathInfoNow = await GetPathKindAsync(path, cancellationToken).ConfigureAwait(false);
            if (pathInfoNow != FilePathKind.Missing)
                await EnsurePathWritableAsync(path, cancellationToken).ConfigureAwait(false);
            else
                await EnsureParentWritableAsync(parentPath, cancellationToken).ConfigureAwait(false);

            var parentDelta = EnsureDeltaFolder(parentPath);
            var initialExists = SourceNodeExists(path, expectDirectory: false);
            var statusChangedAt = DateTimeOffset.UtcNow;
            var file = GetOrCreateFile(parentDelta, leafName, initialExists, modifiedAt ?? statusChangedAt, statusChangedAt, prepared: null);

            var normalizedSource = contentSource.Kind == FileContentSourceKind.None
                ? FileContentSource.FromInline(ReadOnlyMemory<byte>.Empty)
                : contentSource;
            file.SetContent(normalizedSource);
            // Published storage stays charged until this tree is disposed.
            contentMemory = null;
            pathMetadataBytes = 0;
            file.Change = initialExists ? DeltaChangeKind.Modified : DeltaChangeKind.Created;

            return true;
        }
        finally
        {
            contentMemory?.Dispose();
            ReleaseUnpublishedPath(pathMetadataBytes);
        }
    }

    /// <summary>
    /// Gets the current diff between the initial tree and the mutated tree.
    /// </summary>
    public TreeDiff GetDiff()
    {
        return GetDiff(FileTreeDiffOptions.Default);
    }

    /// <summary>
    /// Gets the current diff between the initial tree and the mutated tree.
    /// </summary>
    /// <param name="options">The diff extraction options.</param>
    /// <exception cref="InvalidOperationException">
    /// Thrown when forcing blob content; use <see cref="GetDiffAsync(FileTreeDiffOptions, CancellationToken)"/>.
    /// </exception>
    public TreeDiff GetDiff(FileTreeDiffOptions options)
    {
        if (options.ForceContentToBlob)
        {
            throw new InvalidOperationException("Use GetDiffAsync to force blob content.");
        }

        var changes = new List<DiffTreeChange>();
        CollectChanges(_deltaRoot, PathUtilities.RootPath, changes, options);
        return new TreeDiff(changes);
    }

    /// <summary>
    /// Gets the current diff between the initial tree and the mutated tree.
    /// </summary>
    /// <param name="options">The diff extraction options.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    public async Task<TreeDiff> GetDiffAsync(
        FileTreeDiffOptions options,
        CancellationToken cancellationToken = default)
    {
        var changes = new List<DiffTreeChange>();
        await CollectChangesAsync(_deltaRoot, PathUtilities.RootPath, changes, options, cancellationToken)
            .ConfigureAwait(false);
        return new TreeDiff(changes);
    }

    /// <summary>
    /// Attempts to get the diff entry for a specific path in the delta overlay.
    /// </summary>
    /// <param name="path">The absolute UTF-8 path to inspect.</param>
    /// <param name="change">The matching change entry when one exists.</param>
    public bool TryGetDiffForPath(string path, out DiffTreeChange change)
    {
        return TryGetDiffForPath(path, out change, FileTreeDiffOptions.Default);
    }

    /// <summary>
    /// Attempts to get the diff entry for a specific path in the delta overlay.
    /// </summary>
    /// <param name="path">The absolute UTF-8 path to inspect.</param>
    /// <param name="change">The matching change entry when one exists.</param>
    /// <param name="options">The diff extraction options.</param>
    /// <exception cref="InvalidOperationException">
    /// Thrown when forcing blob content; use <see cref="TryGetDiffForPathAsync(string, FileTreeDiffOptions, CancellationToken)"/>.
    /// </exception>
    public bool TryGetDiffForPath(string path, out DiffTreeChange change, FileTreeDiffOptions options)
    {
        if (options.ForceContentToBlob)
        {
            throw new InvalidOperationException("Use TryGetDiffForPathAsync to force blob content.");
        }

        PathUtilities.EnsureAbsolutePath(path);
        change = default;

        if (IsRoot(path))
            return false;

        if (!TryResolveDeltaNode(path, out var deltaNode))
            return false;

        if (deltaNode.Change == DeltaChangeKind.None)
            return false;

        if (deltaNode is DeltaFile deltaFile)
        {
            switch (deltaNode.Change)
            {
                case DeltaChangeKind.Created:
                    change = new DiffTreeChange(
                        TreeChangeKind.FileCreated,
                        new ShellPath(path),
                        ToDiffContentSource(GetContentSource(deltaFile), options));
                    return true;
                case DeltaChangeKind.Modified:
                    change = new DiffTreeChange(
                        TreeChangeKind.FileModified,
                        new ShellPath(path),
                        ToDiffContentSource(GetContentSource(deltaFile), options));
                    return true;
                case DeltaChangeKind.Deleted:
                    change = new DiffTreeChange(TreeChangeKind.FileDeleted, new ShellPath(path));
                    return true;
                default:
                    return false;
            }
        }

        if (deltaNode is DeltaFolder)
        {
            switch (deltaNode.Change)
            {
                case DeltaChangeKind.Created:
                    change = new DiffTreeChange(GetDirectoryCreationKind(path), new ShellPath(path));
                    return true;
                case DeltaChangeKind.Deleted:
                    change = new DiffTreeChange(TreeChangeKind.DirectoryDeleted, new ShellPath(path));
                    return true;
                default:
                    return false;
            }
        }

        return false;
    }

    /// <summary>
    /// Attempts to get the diff entry for a specific path in the delta overlay.
    /// </summary>
    /// <param name="path">The absolute UTF-8 path to inspect.</param>
    /// <param name="options">The diff extraction options.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A tuple indicating whether a change was found and the corresponding change.</returns>
    public async Task<(bool Found, DiffTreeChange Change)> TryGetDiffForPathAsync(
        string path,
        FileTreeDiffOptions options,
        CancellationToken cancellationToken = default)
    {
        if (!options.ForceContentToBlob)
        {
            return TryGetDiffForPath(path, out var syncChange, options)
                ? (true, syncChange)
                : (false, default);
        }

        PathUtilities.EnsureAbsolutePath(path);
        if (IsRoot(path))
            return (false, default);

        if (!TryResolveDeltaNode(path, out var deltaNode))
            return (false, default);

        if (deltaNode.Change == DeltaChangeKind.None)
            return (false, default);

        if (deltaNode is DeltaFile deltaFile)
        {
            switch (deltaNode.Change)
            {
                case DeltaChangeKind.Created:
                {
                    var content = await ToDiffContentSourceAsync(GetContentSource(deltaFile), options, cancellationToken)
                        .ConfigureAwait(false);
                    return (true, new DiffTreeChange(TreeChangeKind.FileCreated, new ShellPath(path), content));
                }
                case DeltaChangeKind.Modified:
                {
                    var content = await ToDiffContentSourceAsync(GetContentSource(deltaFile), options, cancellationToken)
                        .ConfigureAwait(false);
                    return (true, new DiffTreeChange(TreeChangeKind.FileModified, new ShellPath(path), content));
                }
                case DeltaChangeKind.Deleted:
                    return (true, new DiffTreeChange(TreeChangeKind.FileDeleted, new ShellPath(path)));
                default:
                    return (false, default);
            }
        }

        if (deltaNode is DeltaFolder)
        {
            switch (deltaNode.Change)
            {
                case DeltaChangeKind.Created:
                    return (true, new DiffTreeChange(GetDirectoryCreationKind(path), new ShellPath(path)));
                case DeltaChangeKind.Deleted:
                    return (true, new DiffTreeChange(TreeChangeKind.DirectoryDeleted, new ShellPath(path)));
                default:
                    return (false, default);
            }
        }

        return (false, default);
    }

    /// <summary>
    /// Resolves the path kind without retrieving file bytes or requiring an exact size.
    /// </summary>
    /// <param name="path">The absolute UTF-8 path to inspect.</param>
    public async ValueTask<FilePathKind> GetPathKindAsync(string path, CancellationToken cancellationToken)
    {
        PathUtilities.EnsureAbsolutePath(path);
        cancellationToken.ThrowIfCancellationRequested();
        var delta = TryResolveDelta(path, out var invalid);
        if (invalid || delta != null)
            return GetEffectivePathKind(null, delta);
        var (_, source, effectiveDelta) = await TryResolveLoadedEffectiveNodeAsync(path, cancellationToken).ConfigureAwait(false);
        return GetEffectivePathKind(source, effectiveDelta);
    }

    private static FilePathKind GetEffectivePathKind(SourceNode? source, DeltaNode? delta)
    {
        if (delta is { Change: DeltaChangeKind.Deleted })
            return FilePathKind.Missing;
        return delta switch
        {
            DeltaFile => FilePathKind.File,
            DeltaFolder => FilePathKind.Directory,
            _ => source switch
            {
                SourceFileNode { Content: not null } => FilePathKind.File,
                SourceDirectoryNode => FilePathKind.Directory,
                _ => FilePathKind.Missing
            }
        };
    }

    /// <summary>Gets available metadata, retrieving content only when explicitly asked to resolve its size.</summary>
    public async ValueTask<FilePathInfo> GetPathInfoAsync(
        string path,
        FileSizeRequest sizeRequest,
        CancellationToken cancellationToken)
    {
        PathUtilities.EnsureAbsolutePath(path);

        if (IsRoot(path))
        {
            if (!_sourceRootNode.IsLoaded)
                await EnsureSourcePathLoadedAsync(PathUtilities.RootPath, cancellationToken).ConfigureAwait(false);

            return new FilePathInfo(FilePathKind.Directory, GetSourceMetadata(_sourceRootNode, 0));
        }

        // A staged entry supplies its own metadata; its previous provider path may no longer exist.
        var staged = TryResolveDelta(path, out var invalid);
        if (invalid)
            return new FilePathInfo(FilePathKind.Missing, default);
        var (hasEffectiveNode, sourceNode, deltaNode) = staged != null
            ? (true, (SourceNode?)null, staged)
            : await TryResolveLoadedEffectiveNodeAsync(path, cancellationToken).ConfigureAwait(false);

        var hasSourceNode = sourceNode != null;
        if (!hasEffectiveNode)
            return new FilePathInfo(FilePathKind.Missing, default);

        var hasDeltaNode = deltaNode != null;
        if (!hasSourceNode && !hasDeltaNode)
            return new FilePathInfo(FilePathKind.Missing, default);

        if (deltaNode is DeltaFolder deltaFolder)
        {
            if (deltaFolder.Change == DeltaChangeKind.Deleted)
                return new FilePathInfo(FilePathKind.Missing, default);

            return new FilePathInfo(FilePathKind.Directory, GetDeltaMetadata(deltaFolder));
        }

        if (deltaNode is DeltaFile deltaFile)
        {
            if (deltaFile.Change == DeltaChangeKind.Deleted)
                return new FilePathInfo(FilePathKind.Missing, default);

            return new FilePathInfo(FilePathKind.File, GetDeltaMetadata(deltaFile));
        }

        if (sourceNode is SourceDirectoryNode sourceDirectory)
        {
            return new FilePathInfo(FilePathKind.Directory, GetSourceMetadata(sourceDirectory, 0));
        }

        if (sourceNode is SourceFileNode { Content: { } sourceContent } sourceFile)
        {
            var size = sourceContent.Size;
            if (size == null && sizeRequest == FileSizeRequest.Exact)
            {
                var (found, content, _) = await TryGetSourceFileContentAsync(path, cancellationToken).ConfigureAwait(false);
                if (!found)
                    return new FilePathInfo(FilePathKind.Missing, default);
                size = content.Size ?? throw new InvalidOperationException("Materialized content requires a size.");
            }
            return new FilePathInfo(FilePathKind.File, GetSourceMetadata(sourceFile, size));
        }

        return new FilePathInfo(FilePathKind.Missing, default);
    }
    /// <summary>
    /// Attempts to open a file for writing, optionally allowing reads.
    /// </summary>
    /// <param name="path">The absolute file path.</param>
    /// <param name="mode">The requested write mode.</param>
    /// <param name="creationMode">Whether the destination must exist, must be absent, or may be created.</param>
    /// <param name="forceBlobContent">Whether completed output must be published as a blob.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    internal async Task<(IFileDescriptor? Descriptor, OperationError? Error)> TryOpenWritableFileAsync(
        string path,
        WritableFileOpenMode mode,
        FileCreationMode creationMode,
        bool forceBlobContent,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        PathUtilities.EnsureAbsolutePath(path);
        var truncate = mode == WritableFileOpenMode.WriteTruncate;
        var hasSourceFile = false;
        if (creationMode != FileCreationMode.OpenOrCreate)
        {
            await LoadEntryParentAsync(path, loadKnownChildMetadata: creationMode == FileCreationMode.OpenExisting,
                cancellationToken).ConfigureAwait(false);
            if (ValidateDestination(path, creationMode, sourceIsDirectory: false,
                    requireWritableParent: false, out hasSourceFile) is { } error)
                return (null, creationMode == FileCreationMode.OpenExisting && error.Error.Kind == OperationErrorKind.NotFound
                    ? await MissingPathErrorAsync(path, error.Error.Message, cancellationToken).ConfigureAwait(false) : error.Error);
        }
        if (!TryGetParentAndLeaf(path, out var parentPath, out var leafName))
            return (null, new OperationError("Is a directory\n") { Kind = OperationErrorKind.IsDirectory });

        // The constrained creation modes already checked existence and permissions.
        if (creationMode == FileCreationMode.OpenOrCreate)
        {
            var parentInfo = await GetPathKindAsync(parentPath, cancellationToken).ConfigureAwait(false);
            if (parentInfo == FilePathKind.Missing)
                // The parent is already known missing; classify its ancestors without looking it up again.
                return (null, await MissingPathErrorAsync(parentPath, "No such file or directory\n", cancellationToken)
                    .ConfigureAwait(false));

            if (parentInfo != FilePathKind.Directory)
                return (null, new OperationError("Not a directory\n") { Kind = OperationErrorKind.NotDirectory });

            if (TryResolveDirectory(path, out _))
                return (null, new OperationError("Is a directory\n") { Kind = OperationErrorKind.IsDirectory });

            (hasSourceFile, _, _) = await TryGetSourceFileHandleAsync(path, cancellationToken).ConfigureAwait(false);
            var (hasEffectiveFile, _) = await TryResolveFileAsync(path, cancellationToken).ConfigureAwait(false);
            var permissionError = hasEffectiveFile
                ? await CheckPathWritableAsync(path, cancellationToken).ConfigureAwait(false)
                : await CheckParentWritableAsync(parentPath, cancellationToken).ConfigureAwait(false);
            if (permissionError is { } denied)
                return (null, denied.Error);
        }
        cancellationToken.ThrowIfCancellationRequested();

        // Reads, copies and append opens select the same captured content, including copy fallbacks.
        // Truncation discards it, and blob descriptors stream their own append prefix.
        var content = truncate || creationMode == FileCreationMode.CreateNew
            ? FileContentSource.None
            : await GetFileContentAsync(path, cancellationToken).ConfigureAwait(false);
        // Content preparation can refresh provider metadata. Recheck the existing destination
        // from cached state before publishing, without another provider lookup.
        if (!truncate && creationMode == FileCreationMode.OpenExisting
            && ValidateDestination(path, creationMode, sourceIsDirectory: false,
                requireWritableParent: false, out hasSourceFile) is { } finalError)
            return (null, finalError.Error);
        cancellationToken.ThrowIfCancellationRequested();
        var parentDelta = EnsureDeltaFolder(parentPath);

        // Prepare the descriptor before publishing a delta: a refused allocation must not hide
        // an existing source file behind an empty delta entry.
        parentDelta.Children.TryGetValue(leafName, out var existing);
        if (existing is not DeltaFile)
            PrepareDeltaEntry(leafName);
        var target = existing as DeltaFile ?? new DeltaFile(leafName, DateTimeOffset.UtcNow, null, MemoryBudget);
        try
        {
            target.PrepareMergeForOpenWriters(openingReadWrite: mode == WritableFileOpenMode.ReadWrite);

            var initialContent = content.Blob == null && content.HasInlineContent
                ? content.InlineContent
                : ReadOnlyMemory<byte>.Empty;
            // Existing deltas already retain the selected content, including source-copy fallbacks.
            // Capture an initial snapshot only when publishing it for the first time.
            if (target.ContentKind == FileContentSourceKind.None)
                initialContent = ScopedMemory.Copy(initialContent, MemoryBudget);
            IFileDescriptor descriptor;
            if (truncate && OpenTruncatedOutput is { } open)
                descriptor = open();
            else if (mode == WritableFileOpenMode.ReadWrite)
            {
                // Read/write retention applies to the merged publication, not its temporary payload.
                descriptor = new BlobFileDescriptor(_store, ReadOnlyMemory<byte>.Empty, includeSourceOnWrite: false)
                    { MemoryBudget = MemoryBudget };
            }
            else
                descriptor = content.Blob is { } blob
                    ? new BlobFileDescriptor(_store, blob, content.ContentSize, includeSourceOnWrite: !truncate)
                        { MemoryBudget = MemoryBudget, ForceBlobContent = forceBlobContent }
                    : new BlobFileDescriptor(_store, initialContent, includeSourceOnWrite: !truncate)
                        { MemoryBudget = MemoryBudget, ForceBlobContent = forceBlobContent };

            if (truncate)
                await descriptor.WriteAsync(ReadOnlyMemory<byte>.Empty, cancellationToken).ConfigureAwait(false);

            var (_, source, delta) = ResolveKnownEffectiveNode(path);
            var timestamp = DateTimeOffset.UtcNow;
            // An append or read/write open only changes timestamps when it creates a file.
            var preservesContent = !truncate && content.Kind != FileContentSourceKind.None;
            var modifiedAt = preservesContent ? delta?.ModifiedAt ?? source?.ModifiedAt ?? timestamp : timestamp;
            var statusChangedAt = preservesContent ? (delta != null ? delta.StatusChangedAt : source?.StatusChangedAt) : timestamp;
            target = GetOrCreateFile(parentDelta, leafName, hasSourceFile, modifiedAt, statusChangedAt, target);
            // Diff snapshots can run before a redirection closes, so publish its open-time content now.
            if (truncate)
                target.SetContent(FileContentSource.FromInline(ReadOnlyMemory<byte>.Empty));
            else if (target.ContentKind == FileContentSourceKind.None)
            {
                if (content.Blob is { } initialBlob)
                    target.SetContent(FileContentSource.FromBlob(initialBlob, content.ContentSize));
                else
                    target.SetContent(FileContentSource.FromInline(initialContent));
            }

            target.OpenWriter();
            return (new DeltaFileDescriptor(target, descriptor, this, mode, content, forceBlobContent), null);
        }
        finally
        {
            // Failed opens never acquire a writer; existing writers retain their shared scratch.
            target.ReleaseIdleMergeBuffer();
        }
    }

    private async ValueTask<(bool Found, DeltaFile? DeltaFile)> TryResolveFileAsync(
        string path,
        CancellationToken cancellationToken)
    {
        var (hasEffectiveNode, sourceNode, deltaNode) = await TryResolveEffectiveNodeAsync(path, cancellationToken)
            .ConfigureAwait(false);
        if (!hasEffectiveNode) return (false, null);

        if (deltaNode is DeltaFolder) return (false, null);

        if (deltaNode is DeltaFile resolvedDelta)
        {
            return resolvedDelta.Change == DeltaChangeKind.Deleted
                ? (false, null)
                : (true, resolvedDelta);
        }

        return (sourceNode is SourceFileNode, null);
    }

    /// <summary>
    /// Resolves a directory path to initial and delta representations, if any.
    /// </summary>
    /// <param name="path">The absolute directory path.</param>
    /// <param name="deltaFolder">The delta folder node when present.</param>
    private bool TryResolveDirectory(string path, out DeltaFolder? deltaFolder)
    {
        deltaFolder = null;

        if (!TryResolveEffectiveNode(path, out var sourceNode, out var deltaNode))
            return false;

        if (deltaNode is DeltaFile)
            return false;

        if (deltaNode is DeltaFolder resolvedDelta)
        {
            if (resolvedDelta.Change == DeltaChangeKind.Deleted)
                return false;

            deltaFolder = resolvedDelta;
            return true;
        }

        return sourceNode is SourceDirectoryNode;
    }

    /// <summary>
    /// Resolves a path to the source-backed node and delta node, if any.
    /// </summary>
    private bool TryResolveEffectiveNode(string path, out SourceNode? sourceNode, out DeltaNode? deltaNode)
    {
        var initial = IsRoot(path) ? _sourceRootNode
            : TryResolveSourceNode(path, out var source) ? source : null;
        var resolved = ResolveEffectiveNode(path, initial);
        sourceNode = resolved.SourceNode;
        deltaNode = resolved.DeltaNode;
        return resolved.HasEffectiveNode;
    }

    /// <summary>Revalidates prepared metadata without fetching or blocking on the source.</summary>
    private (bool HasEffectiveNode, SourceNode? SourceNode, DeltaNode? DeltaNode) ResolveKnownEffectiveNode(string path)
    {
        TryResolveKnownSourceNode(path, out var source);
        return ResolveEffectiveNode(path, source);
    }

    private (bool HasEffectiveNode, SourceNode? SourceNode, DeltaNode? DeltaNode) ResolveEffectiveNode(string path, SourceNode? source)
    {
        if (IsRoot(path))
            return (true, _sourceRootNode, _deltaRoot);
        var delta = TryResolveDelta(path, out var invalid);
        if (invalid || delta is DeltaFolder { Change: DeltaChangeKind.Created })
            source = null;
        return (source != null || delta != null, source, delta);
    }

    /// <summary>Resolves source metadata and overlay state without materializing file content.</summary>
    private async ValueTask<(bool HasEffectiveNode, SourceNode? SourceNode, DeltaNode? DeltaNode)> TryResolveLoadedEffectiveNodeAsync(
        string path, CancellationToken cancellationToken)
    {
        var resolved = await TryResolveEffectiveNodeAsync(path, cancellationToken).ConfigureAwait(false);
        if (resolved.SourceNode is not { IsLoaded: false })
            return resolved;
        await EnsureSourcePathLoadedAsync(path, cancellationToken).ConfigureAwait(false);
        return await TryResolveEffectiveNodeAsync(path, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<(bool HasEffectiveNode, SourceNode? SourceNode, DeltaNode? DeltaNode)> TryResolveEffectiveNodeAsync(
        string path,
        CancellationToken cancellationToken)
    {
        if (IsRoot(path)) return (true, _sourceRootNode, _deltaRoot);
        var delta = TryResolveDelta(path, out var invalid);
        if (invalid || delta is DeltaFolder { Change: DeltaChangeKind.Created })
            return (delta != null, null, delta);
        var sourceNode = await TryResolveSourceNodeAsync(path, cancellationToken).ConfigureAwait(false);
        return ResolveEffectiveNode(path, sourceNode);
    }

    private DeltaNode? TryResolveDelta(string absolutePath, out bool invalid)
    {
        invalid = false;
        var span = absolutePath.AsSpan();
        var index = 0;
        var current = _deltaRoot;
        var hidesSource = false;
        while (TryReadSegment(span, ref index, out var start, out var length, out var isLast))
        {
            hidesSource |= current.Change == DeltaChangeKind.Created;
            var segment = absolutePath.Substring(start, length);
            if (!current.Children.TryGetValue(segment, out var child))
            {
                invalid = hidesSource;
                return null;
            }

            if (child.Change == DeltaChangeKind.Deleted)
            {
                invalid = true;
                return null;
            }

            if (isLast)
                return GetEntryDelta(child);

            if (child is not DeltaFolder folder)
            {
                invalid = true;
                return null;
            }

            current = folder;
        }

        return null;
    }

    /// <summary>Unchanged folders only hold child edits; the entry itself still belongs to the source.</summary>
    private static DeltaNode? GetEntryDelta(DeltaNode? node) =>
        node is { Change: not DeltaChangeKind.None } ? node : null;

    /// <summary>
    /// Attempts to resolve a delta node by absolute path, including deleted entries.
    /// </summary>
    /// <param name="path">The absolute path.</param>
    /// <param name="deltaNode">The resolved delta node when present.</param>
    private bool TryResolveDeltaNode(string path, [NotNullWhen(true)] out DeltaNode? deltaNode)
    {
        deltaNode = null;
        if (IsRoot(path))
        {
            deltaNode = _deltaRoot;
            return true;
        }

        var span = path.AsSpan();
        var index = 0;
        var current = _deltaRoot;

        while (TryReadSegment(span, ref index, out var start, out var length, out var isLast))
        {
            var segment = path.Substring(start, length);
            if (!current.Children.TryGetValue(segment, out var child))
                return false;

            if (isLast)
            {
                deltaNode = child;
                return true;
            }

            if (child is not DeltaFolder folder)
                return false;

            if (child.Change == DeltaChangeKind.Deleted)
                return false;

            current = folder;
        }

        return false;
    }

    private async ValueTask<(bool Found, string ParentPath, string LeafName)> TryGetExistingParentDirectoryAsync(
        string path,
        CancellationToken cancellationToken)
    {
        if (!TryGetParentAndLeaf(path, out var parentPath, out var leafName))
            return (false, string.Empty, string.Empty);

        var pathInfo = await GetPathKindAsync(parentPath, cancellationToken).ConfigureAwait(false);
        return (pathInfo == FilePathKind.Directory, parentPath, leafName);
    }

    /// <summary>
    /// Splits a non-root absolute path into parent path and leaf name without requiring existence.
    /// </summary>
    private static bool TryGetParentAndLeaf(string path, out string parentPath, out string leafName)
    {
        parentPath = string.Empty;
        leafName = string.Empty;

        var span = path.AsSpan();
        var index = 0;
        while (TryReadSegment(span, ref index, out var start, out var length, out var isLast))
        {
            if (!isLast)
                continue;

            leafName = path.Substring(start, length);
            parentPath = GetParentPath(path, start);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Ensures every segment in the provided absolute directory path exists as a directory.
    /// </summary>
    private async ValueTask<bool> EnsureDirectoryPathExistsAsync(string path, CancellationToken cancellationToken)
    {
        PathUtilities.EnsureAbsolutePath(path);

        if (IsRoot(path))
            return true;

        var segments = GetPathSegments(path);
        var current = PathUtilities.RootPath;
        foreach (var segment in segments)
        {
            current = current == PathUtilities.RootPath
                ? PathUtilities.RootPath + segment
                : current + "/" + segment;

            var pathInfo = await GetPathKindAsync(current, cancellationToken).ConfigureAwait(false);
            if (pathInfo != FilePathKind.Missing)
            {
                if (pathInfo != FilePathKind.Directory)
                    return false;

                continue;
            }

            if (!await CreateDirectoryAsync(current, cancellationToken).ConfigureAwait(false))
                return false;
        }

        return true;
    }
    /// <summary>
    /// Ensures that the delta tree contains a folder entry for the provided path.
    /// </summary>
    /// <param name="path">The absolute path.</param>
    private DeltaFolder EnsureDeltaFolder(string path)
    {
        if (IsRoot(path))
            return _deltaRoot;

        var span = path.AsSpan();
        var index = 0;
        var currentDelta = _deltaRoot;
        // Callers have already resolved the parent directory. Reuse that knowledge without
        // loading unrelated root entries merely to record a change below it.
        SourceDirectoryNode? currentSource = _sourceRootNode;

        while (TryReadSegment(span, ref index, out var start, out var length, out _))
        {
            if (currentDelta.Change == DeltaChangeKind.Created)
                currentSource = null;
            var segmentMemory = path.Substring(start, length);
            SourceDirectoryNode? sourceChildFolder = null;
            if (currentSource != null
                && currentSource.Children.TryGetValue(segmentMemory, out var sourceChild)
                && sourceChild is SourceDirectoryNode sourceDirectory)
            {
                sourceChildFolder = sourceDirectory;
            }

            if (currentDelta.Children.TryGetValue(segmentMemory, out var existing))
            {
                if (existing is not DeltaFolder existingFolder)
                {
                    throw new InvalidOperationException("Expected a folder entry in the delta tree.");
                }

                currentDelta = existingFolder;
            }
            else
            {
                PrepareDeltaEntry(segmentMemory);
                var timestamp = DateTimeOffset.UtcNow;
                var created = new DeltaFolder(segmentMemory, sourceChildFolder?.ModifiedAt ?? timestamp,
                    sourceChildFolder != null ? sourceChildFolder.StatusChangedAt : timestamp)
                {
                    Change = sourceChildFolder != null ? DeltaChangeKind.None : DeltaChangeKind.Created,
                    Permission = sourceChildFolder?.Permission ?? FileTreePermission.ReadWrite
                };
                if (sourceChildFolder is not null)
                    created.IdentityToken = sourceChildFolder.IdentityToken;

                SetDeltaEntry(currentDelta, created);
                currentDelta = created;
            }

            currentSource = sourceChildFolder;
        }

        return currentDelta;
    }

    /// <summary>
    /// Gets or creates a delta file entry under the provided parent folder.
    /// </summary>
    /// <param name="parent">The delta parent folder.</param>
    /// <param name="name">The leaf name to look up.</param>
    /// <param name="initialExists">True when the file exists in the initial tree.</param>
    /// <param name="modifiedAt">The last modification time to record.</param>
    /// <param name="statusChangedAt">The last status change time, or null when unknown.</param>
    /// <param name="prepared">An unpublished node whose open-time storage has already been admitted, if any.</param>
    private DeltaFile GetOrCreateFile(
        DeltaFolder parent,
        string name,
        bool initialExists,
        DateTimeOffset modifiedAt,
        DateTimeOffset? statusChangedAt,
        DeltaFile? prepared)
    {
        if (!parent.Children.TryGetValue(name, out var existing))
            return CreateNew(name);

        if (existing is DeltaFolder existingFolder)
        {
            if (existingFolder.Change != DeltaChangeKind.Deleted)
                throw new InvalidOperationException("Cannot overwrite a directory with a file.");
        }

        if (existing is not DeltaFile existingFile)
            return CreateNew(name);

        // Admission precedes changing metadata as well as replacing published bytes.
        existingFile.PrepareMergeForOpenWriters(openingReadWrite: false);
        if (existingFile.Change == DeltaChangeKind.Deleted)
            existingFile.IdentityToken = new object();

        if (existingFile.Change != DeltaChangeKind.Created)
            existingFile.Change = initialExists ? DeltaChangeKind.Modified : DeltaChangeKind.Created;

        existingFile.ModifiedAt = modifiedAt;
        existingFile.StatusChangedAt = statusChangedAt;
        return existingFile;

        DeltaFile CreateNew(string segment)
        {
            PrepareDeltaEntry(segment);
            var created = prepared ?? new DeltaFile(segment, modifiedAt, statusChangedAt, MemoryBudget);
            created.ModifiedAt = modifiedAt;
            created.StatusChangedAt = statusChangedAt;
            created.Change = initialExists ? DeltaChangeKind.Modified : DeltaChangeKind.Created;
            created.Permission = FileTreePermission.ReadWrite;
            if (initialExists)
            {
                var path = PathUtilities.CombinePath(GetParentPathFromDelta(parent), segment);
                var (found, source, delta) = ResolveKnownEffectiveNode(path);
                if (found)
                    created.Permission = ResolvePermission(delta?.Permission ?? source?.Permission ?? FileTreePermission.Default);
                // Moving a live source file into the overlay preserves the object, not just its bytes.
                if (existing is null && source is SourceFileNode sourceFile)
                    created.IdentityToken = sourceFile.IdentityToken;
            }

            SetDeltaEntry(parent, created);
            return created;
        }
    }

    /// <summary>
    /// Resolves the content source for a copied file.
    /// </summary>
    /// <param name="sourcePath">The absolute source path.</param>
    /// <param name="deltaFile">The delta file when present.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    private async ValueTask<FileContentSource> GetContentSourceAsync(
        string sourcePath,
        DeltaFile? deltaFile,
        CancellationToken cancellationToken)
    {
        var read = await ResolveReadContentAsync(sourcePath, deltaFile, cancellationToken).ConfigureAwait(false);
        if (read is not { } content)
            return FileContentSource.None;
        var initialPath = deltaFile == null ? sourcePath
            : deltaFile.ContentKind == FileContentSourceKind.InitialPath ? deltaFile.InitialPath : null;
        content = await MaterializeContentAsync(initialPath ?? sourcePath, content, cancellationToken).ConfigureAwait(false);
        return ToContentSource(content, initialPath);
    }

    /// <summary>
    /// Returns the content captured by a delta, without mixing it with a newer source version.
    /// </summary>
    /// <param name="deltaFile">The delta file.</param>
    private static FileContentSource GetContentSource(DeltaFile deltaFile)
    {
        return deltaFile.ContentKind switch
        {
            FileContentSourceKind.InitialPath => deltaFile.HasFallbackInlineContent
                ? FileContentSource.FromInitialPathWithInline(
                    deltaFile.InitialPath,
                    deltaFile.GetFallbackInlineContent(),
                    deltaFile.Blob)
                : FileContentSource.FromInitialPath(
                    deltaFile.InitialPath,
                    deltaFile.Length,
                    deltaFile.Blob),
            FileContentSourceKind.Inline => FileContentSource.FromInline(deltaFile.GetInlineContent()),
            FileContentSourceKind.Blob => deltaFile.Blob == null
                ? FileContentSource.None
                : FileContentSource.FromBlob(deltaFile.Blob, deltaFile.Length),
            _ => FileContentSource.None
        };
    }

    /// <summary>
    /// Converts a file content source into a diff content source representation.
    /// </summary>
    /// <param name="contentSource">The content source to convert.</param>
    /// <summary>
    /// Converts a file content source into a diff content source using the provided options.
    /// </summary>
    private DiffContentSource ToDiffContentSource(FileContentSource contentSource, FileTreeDiffOptions options)
    {
        if (!options.ForceContentToBlob)
        {
            return ToDiffContentSource(contentSource);
        }

        throw new InvalidOperationException("Use async diff APIs to force blob content.");
    }

    /// <summary>
    /// Converts a file content source into a diff content source using async blob materialization.
    /// </summary>
    private async ValueTask<DiffContentSource> ToDiffContentSourceAsync(
        FileContentSource contentSource,
        FileTreeDiffOptions options,
        CancellationToken cancellationToken)
    {
        if (!options.ForceContentToBlob)
        {
            return ToDiffContentSource(contentSource);
        }

        if (await TryGetForcedBlobSourceAsync(contentSource, cancellationToken).ConfigureAwait(false) is { } forced)
        {
            return forced;
        }

        return ToDiffContentSource(contentSource);
    }

    private static DiffContentSource ToDiffContentSource(FileContentSource contentSource)
    {
        return contentSource.Kind switch
        {
            FileContentSourceKind.None => DiffContentSource.None,
            FileContentSourceKind.Inline => DiffContentSource.FromInline(contentSource.InlineContent, contentSource.Blob),
            FileContentSourceKind.Blob => contentSource.Blob == null
                ? DiffContentSource.None
                : DiffContentSource.FromBlob(contentSource.Blob, contentSource.ContentSize),
            FileContentSourceKind.InitialPath => contentSource.HasInlineContent
                ? DiffContentSource.FromInitialPathWithInline(
                    contentSource.InitialPath,
                    contentSource.InlineContent,
                    contentSource.Blob)
                : contentSource.Blob != null
                    ? DiffContentSource.FromInitialPath(
                        contentSource.InitialPath,
                        contentSource.Blob,
                        contentSource.ContentSize)
                    : DiffContentSource.FromInitialPath(
                        contentSource.InitialPath,
                        contentSource.ContentSize),
            _ => DiffContentSource.None
        };
    }

    /// <summary>
    /// Attempts to materialize the content source into a blob-backed diff source.
    /// </summary>
    private async ValueTask<DiffContentSource?> TryGetForcedBlobSourceAsync(
        FileContentSource contentSource,
        CancellationToken cancellationToken)
    {
        switch (contentSource.Kind)
        {
            case FileContentSourceKind.Blob:
                return contentSource.Blob == null
                    ? null
                    : DiffContentSource.FromBlob(contentSource.Blob, contentSource.ContentSize);
            case FileContentSourceKind.Inline:
                return DiffContentSource.FromBlob(
                    await CreateBlobFromInlineAsync(contentSource.InlineContent, cancellationToken).ConfigureAwait(false),
                    contentSource.InlineContent.Length);
            case FileContentSourceKind.InitialPath:
                if (contentSource.Blob != null)
                {
                    return DiffContentSource.FromBlob(contentSource.Blob, contentSource.ContentSize);
                }

                if (contentSource.HasInlineContent)
                {
                    return DiffContentSource.FromBlob(
                        await CreateBlobFromInlineAsync(contentSource.InlineContent, cancellationToken).ConfigureAwait(false),
                        contentSource.InlineContent.Length);
                }

                var (found, sourceContent, _) = await TryGetSourceFileContentAsync(contentSource.InitialPath, cancellationToken)
                    .ConfigureAwait(false);
                if (!found)
                {
                    return null;
                }

                return DiffContentSource.FromBlob(
                    await CreateBlobFromSourceContentAsync(sourceContent, cancellationToken).ConfigureAwait(false),
                    sourceContent.Size ?? throw new InvalidOperationException("Materialized content requires a size."));
            default:
                return null;
        }
    }

    /// <summary>
    /// Writes inline content into the blob store.
    /// </summary>
    private async Task<IReadBlobRef> CreateBlobFromInlineAsync(
        ReadOnlyMemory<byte> content,
        CancellationToken cancellationToken)
    {
        var writer = _store.StartWriting();
        if (!content.IsEmpty)
        {
            await writer.WriteAsync(content, cancellationToken).ConfigureAwait(false);
        }

        var written = await writer.CommitAsync(cancellationToken).ConfigureAwait(false);
        return _store[written.Hash];
    }

    private async Task<IReadBlobRef> CreateBlobFromSourceContentAsync(
        FileTreeContentHandle content,
        CancellationToken cancellationToken)
    {
        if (content.Blob != null)
        {
            return content.Blob;
        }

        if (content.InMemory is { } inMemory)
        {
            return await CreateBlobFromInlineAsync(inMemory, cancellationToken).ConfigureAwait(false);
        }

        throw new InvalidOperationException("Source content handle does not provide readable content.");
    }

    /// <summary>Admits incoming content and source paths before any destination mutation becomes visible.</summary>
    private FileContentSource CaptureContent(FileContentSource content, IMemoryBudget memoryBudget, out IMemoryReservation? reservation,
        out long pathMetadataBytes)
    {
        reservation = null;
        pathMetadataBytes = 0;
        if (content.Kind == FileContentSourceKind.InitialPath)
        {
            const int StringOverheadBytes = 32;
            var bytes = StringOverheadBytes + (long)sizeof(char) * content.InitialPath.Length;
            _sourceMetadata.Grow(bytes);
            pathMetadataBytes = bytes;
            // Copies and exported diffs can retain this path after the entry is replaced.
            // Like superseded file contents, keep it charged until the tree is disposed.
        }
        return content.Kind == FileContentSourceKind.Inline
            ? FileContentSource.FromInline(ScopedMemory.Copy(content.InlineContent, memoryBudget, out reservation), content.Blob)
            : content;
    }

    private void ReleaseUnpublishedPath(long bytes)
    {
        if (bytes == 0)
            return;
        _sourceMetadata.Resize(_sourceMetadata.Bytes - bytes);
        _sourceMetadata.ReleaseUnusedCapacity();
    }

    /// <summary>Shares metadata construction between path lookups and directory listings.</summary>
    private FileMetadata GetDeltaMetadata(DeltaNode node) =>
        new(node is DeltaFile file ? file.Length : 0, node.ModifiedAt, ResolveAccess(node.Permission),
            node.StatusChangedAt, accessedAt: null, FileSpecialModeBits.None,
            ownershipMatch: null, identity: new FileIdentity(_identityScope, node.IdentityToken));

    private FileMetadata GetSourceMetadata(SourceNode node, long? size) =>
        new(size, node.ModifiedAt, ResolveAccess(node.Permission), node.StatusChangedAt, accessedAt: null,
            FileSpecialModeBits.None, ownershipMatch: null, identity: new FileIdentity(_identityScope, node.IdentityToken));

    /// <summary>
    /// Collects delta changes recursively for diff generation.
    /// </summary>
    /// <param name="folder">The current delta folder.</param>
    /// <param name="path">The absolute path of the current folder.</param>
    /// <param name="changes">The change list to append to.</param>
    private void CollectChanges(
        DeltaFolder folder,
        string path,
        List<DiffTreeChange> changes,
        FileTreeDiffOptions options)
    {
        foreach (var child in folder.Children.Values)
        {
            var childPath = PathUtilities.CombinePath(path, child.Name);
            if (child.Change == DeltaChangeKind.Deleted)
            {
                changes.Add(new DiffTreeChange(
                    child is DeltaFolder ? TreeChangeKind.DirectoryDeleted : TreeChangeKind.FileDeleted,
                    new ShellPath(childPath)));
                continue;
            }

            if (child is DeltaFolder deltaFolder)
            {
                if (child.Change == DeltaChangeKind.Created)
                {
                    changes.Add(new DiffTreeChange(GetDirectoryCreationKind(childPath), new ShellPath(childPath)));
                }

                CollectChanges(deltaFolder, childPath, changes, options);
                continue;
            }

            if (child is not DeltaFile deltaFile) continue;

            if (child.Change == DeltaChangeKind.Created)
            {
                changes.Add(new DiffTreeChange(
                    TreeChangeKind.FileCreated,
                    new ShellPath(childPath),
                    ToDiffContentSource(GetContentSource(deltaFile), options)));
            }
            else if (child.Change == DeltaChangeKind.Modified)
            {
                changes.Add(new DiffTreeChange(
                    TreeChangeKind.FileModified,
                    new ShellPath(childPath),
                    ToDiffContentSource(GetContentSource(deltaFile), options)));
            }
        }
    }

    private async Task CollectChangesAsync(
        DeltaFolder folder,
        string path,
        List<DiffTreeChange> changes,
        FileTreeDiffOptions options,
        CancellationToken cancellationToken)
    {
        foreach (var child in folder.Children.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var childPath = PathUtilities.CombinePath(path, child.Name);
            if (child.Change == DeltaChangeKind.Deleted)
            {
                changes.Add(new DiffTreeChange(
                    child is DeltaFolder ? TreeChangeKind.DirectoryDeleted : TreeChangeKind.FileDeleted,
                    new ShellPath(childPath)));
                continue;
            }

            if (child is DeltaFolder deltaFolder)
            {
                if (child.Change == DeltaChangeKind.Created)
                {
                    changes.Add(new DiffTreeChange(GetDirectoryCreationKind(childPath), new ShellPath(childPath)));
                }

                await CollectChangesAsync(deltaFolder, childPath, changes, options, cancellationToken)
                    .ConfigureAwait(false);
                continue;
            }

            if (child is not DeltaFile deltaFile) continue;

            if (child.Change == DeltaChangeKind.Created)
            {
                var content = await ToDiffContentSourceAsync(GetContentSource(deltaFile), options, cancellationToken)
                    .ConfigureAwait(false);
                changes.Add(new DiffTreeChange(TreeChangeKind.FileCreated, new ShellPath(childPath), content));
            }
            else if (child.Change == DeltaChangeKind.Modified)
            {
                var content = await ToDiffContentSourceAsync(GetContentSource(deltaFile), options, cancellationToken)
                    .ConfigureAwait(false);
                changes.Add(new DiffTreeChange(TreeChangeKind.FileModified, new ShellPath(childPath), content));
            }
        }
    }

    /// <summary>
    /// Computes the parent path for a leaf start index.
    /// </summary>
    /// <param name="path">The absolute path.</param>
    /// <param name="leafStart">The start index of the leaf segment.</param>
    private static string GetParentPath(string path, int leafStart)
    {
        if (leafStart <= 1)
            return PathUtilities.RootPath;

        var end = leafStart - 1;
        while (end > 0 && path[end] == '/') end--;
        return path[..(end + 1)];
    }

    /// <summary>
    /// Reads the next path segment from the provided span.
    /// </summary>
    /// <param name="path">The absolute path span.</param>
    /// <param name="index">The current read offset.</param>
    /// <param name="start">The segment start index.</param>
    /// <param name="length">The segment length.</param>
    /// <param name="isLast">True when the segment is the final one.</param>
    private static bool TryReadSegment(
        ReadOnlySpan<char> path,
        ref int index,
        out int start,
        out int length,
        out bool isLast)
    {
        start = 0;
        length = 0;
        isLast = false;

        while (index < path.Length && path[index] == '/')
            index++;

        if (index >= path.Length)
            return false;

        start = index;
        while (index < path.Length && path[index] != '/')
            index++;

        length = index - start;
        var lookahead = index;
        while (lookahead < path.Length && path[lookahead] == '/')
            lookahead++;

        isLast = lookahead >= path.Length;
        return true;
    }

    /// <summary>
    /// Returns true when the path is the root entry.
    /// </summary>
    /// <param name="path">The absolute path.</param>
    private static bool IsRoot(string path) =>
        path == "/";

    private FileTreePermission ResolvePermission(FileTreePermission permission) =>
        permission == FileTreePermission.Default ? _defaultPermission : permission;

    // The VFS permits reads and execution/search for every entry; only writing is configurable.
    private FileAccessRights ResolveAccess(FileTreePermission permission) =>
        FileAccessRights.Read | FileAccessRights.Execute
        | (ResolvePermission(permission) == FileTreePermission.ReadWrite ? FileAccessRights.Write : FileAccessRights.None);

    private async ValueTask EnsurePathWritableAsync(string path, CancellationToken cancellationToken)
    {
        if (await CheckPathWritableAsync(path, cancellationToken).ConfigureAwait(false) is { } error)
            throw new PermissionDeniedException(error.WithPath().MessageWithoutTerminator);
    }

    private async ValueTask<EntryValidationError?> CheckPathWritableAsync(string path, CancellationToken cancellationToken)
    {
        var (found, permission) = await TryGetPermissionAsync(path, cancellationToken).ConfigureAwait(false);
        if (found && permission == FileTreePermission.ReadWrite)
            return null;

        return new EntryValidationError(path, new OperationError("Permission denied\n") { Kind = OperationErrorKind.PermissionDenied });
    }

    private async ValueTask EnsureParentWritableAsync(string parentPath, CancellationToken cancellationToken)
    {
        if (await CheckParentWritableAsync(parentPath, cancellationToken).ConfigureAwait(false) is { } error)
            throw new PermissionDeniedException(error.WithPath().MessageWithoutTerminator);
    }

    private ValueTask<EntryValidationError?> CheckParentWritableAsync(string parentPath, CancellationToken cancellationToken) =>
        IsRoot(parentPath) ? ValueTask.FromResult<EntryValidationError?>(null) : CheckPathWritableAsync(parentPath, cancellationToken);

    private static string GetParentPathFromDelta(DeltaFolder folder)
    {
        var segments = new List<string>();
        DeltaNode? current = folder;
        while (current != null && current.Name.Length > 0)
        {
            segments.Add(current.Name);
            current = current.Parent;
        }

        if (segments.Count == 0)
            return PathUtilities.RootPath;

        segments.Reverse();
        return PathUtilities.RootPath + string.Join("/", segments);
    }

    /// <summary>
    /// Base class for delta overlay nodes.
    /// </summary>
    /// <param name="name">The node name.</param>
    /// <param name="modifiedAt">The last modification time.</param>
    /// <param name="statusChangedAt">The last status change time, or null when unknown.</param>
    private abstract class DeltaNode(string name, DateTimeOffset modifiedAt, DateTimeOffset? statusChangedAt)
    {
        private object? _identityToken;

        public string Name { get; set; } = name;

        public object IdentityToken
        {
            get => _identityToken ??= new object();
            set => _identityToken = value;
        }

        /// <summary>The last content modification time.</summary>
        public DateTimeOffset ModifiedAt { get; set; } = modifiedAt;

        /// <summary>The last status/path change time, independent of content modification.</summary>
        public DateTimeOffset? StatusChangedAt { get; set; } = statusChangedAt;

        public DeltaChangeKind Change { get; set; }

        public FileTreePermission Permission { get; set; }

        public DeltaFolder? Parent { get; set; }
    }

    /// <summary>
    /// Represents a delta folder entry.
    /// </summary>
    /// <param name="name">The folder name.</param>
    /// <param name="modifiedAt">The last modification time.</param>
    /// <param name="statusChangedAt">The last status change time, or null when unknown.</param>
    private sealed class DeltaFolder(string name, DateTimeOffset modifiedAt, DateTimeOffset? statusChangedAt) : DeltaNode(name, modifiedAt, statusChangedAt)
    {
        public Dictionary<string, DeltaNode> Children { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>
    /// Represents a delta file entry.
    /// </summary>
    /// <param name="name">The file name.</param>
    /// <param name="modifiedAt">The last modification time.</param>
    /// <param name="statusChangedAt">The last status change time, or null when unknown.</param>
    private sealed partial class DeltaFile(string name, DateTimeOffset modifiedAt, DateTimeOffset? statusChangedAt, IMemoryBudget memoryBudget)
        : DeltaNode(name, modifiedAt, statusChangedAt)
    {
        // Owned snapshots are shared by copies and replaced, never modified, by writes.
        // TODO: Release an old snapshot's reservation when its last reader, copy or diff
        // releases it. Replacing this file's content currently leaves that charge with the tree.
        private ReadOnlyMemory<byte> _inlineContent;
        private long _contentSize;
        private ReadOnlyMemory<byte> _fallbackInline = ReadOnlyMemory<byte>.Empty;
        private bool _hasFallbackInline;

        public FileContentSourceKind ContentKind { get; private set; } = FileContentSourceKind.None;

        public string InitialPath { get; private set; } = string.Empty;

        public IReadBlobRef? Blob { get; private set; }

        public long Length => _contentSize;

        public bool HasFallbackInlineContent => _hasFallbackInline;

        /// <summary>Replaces content immediately, superseding older buffered writes.</summary>
        public void SetContent(FileContentSource content)
        {
            ApplyContent(content);
            ResetWrites();
        }

        private void ApplyContent(FileContentSource content)
        {
            if (content.Kind is FileContentSourceKind.Inline or FileContentSourceKind.None)
            {
                SetInlineContent(content.InlineContent);
            }
            else
            {
                _inlineContent = ReadOnlyMemory<byte>.Empty;
                _contentSize = content.ContentSize;
                _fallbackInline = content.InlineContent;
                _hasFallbackInline = content.HasInlineContent;
                ContentKind = content.Kind;
                InitialPath = content.InitialPath;
                Blob = content.Blob;
            }

            _publicationRevision++;
        }

        /// <summary>Shares a tree-owned snapshot; subsequent writes replace each file's content independently.</summary>
        public void SetSharedInlineContent(ReadOnlyMemory<byte> content)
        {
            SetInlineContent(content);
            _publicationRevision++;
            ResetWrites();
        }

        private void SetInlineContent(ReadOnlyMemory<byte> content)
        {
            _inlineContent = content;
            _contentSize = content.Length;
            _fallbackInline = ReadOnlyMemory<byte>.Empty;
            _hasFallbackInline = false;
            ContentKind = FileContentSourceKind.Inline;
            InitialPath = string.Empty;
            Blob = null;
        }

        /// <summary>
        /// Gets the inline content bytes.
        /// </summary>
        public ReadOnlyMemory<byte> GetInlineContent() => _inlineContent;

        /// <summary>
        /// Gets the inline fallback content.
        /// </summary>
        public ReadOnlyMemory<byte> GetFallbackInlineContent() => _fallbackInline;
    }

    private enum DeltaChangeKind
    {
        None,
        Created,
        Modified,
        Deleted
    }
}
