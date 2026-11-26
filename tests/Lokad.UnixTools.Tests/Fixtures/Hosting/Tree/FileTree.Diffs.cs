using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Tree;

namespace Lokad.UnixTools.Tree;

public sealed partial class FileTree
{
    private TreeChangeKind GetDirectoryCreationKind(string path)
    {
        _ = TryGetParentAndLeaf(path, out var parentPath, out var name);
        TryResolveDeltaNode(parentPath, out var parentDelta);
        // A new ancestor already replaces its whole subtree; its children need no second reset.
        for (var ancestor = parentDelta; ancestor != null; ancestor = ancestor.Parent)
            if (ancestor.Change == DeltaChangeKind.Created)
                return TreeChangeKind.DirectoryCreated;
        if (!TryResolveKnownSourceNode(path, out var source))
            return TreeChangeKind.DirectoryCreated;
        TryResolveKnownSourceNode(parentPath, out var parent);
        // An unloaded hint alone does not establish a backing entry to replace.
        return source is { IsLoaded: true }
            || parent is SourceDirectoryNode directory && directory.PartialChildren?.ContainsKey(name) != true
            ? TreeChangeKind.DirectoryReplaced : TreeChangeKind.DirectoryCreated;
    }

    /// <summary>
    /// Applies a set of re-playable diffs onto a potentially different initial tree.
    /// </summary>
    /// <param name="diffs">The diffs to apply.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    public async Task ApplyDiffsAsync(IReadOnlyList<DiffTreeChange> diffs, CancellationToken cancellationToken)
    {
        foreach (var change in diffs)
        {
            switch (change.Kind)
            {
                case TreeChangeKind.DirectoryReplaced:
                    // Replacement is authorized at the directory entry, not separately at its children.
                    var existing = await GetPathKindAsync(change.Path.Path, cancellationToken).ConfigureAwait(false);
                    if (existing == FilePathKind.Directory
                        && !await DeleteDirectoryAsync(change.Path.Path, cancellationToken).ConfigureAwait(false))
                        throw new InvalidOperationException($"Failed to replace directory at '{change.Path}'.");
                    goto case TreeChangeKind.DirectoryCreated;
                case TreeChangeKind.DirectoryCreated:
                    // A created directory may replace a file deleted earlier in the overlay.
                    // The final diff carries the replacement kind, as file creation already does.
                    if (await GetPathKindAsync(change.Path.Path, cancellationToken).ConfigureAwait(false) == FilePathKind.File
                        && await DeleteFileAsync(change.Path.Path, cancellationToken).ConfigureAwait(false) is { } deletionError)
                        throw new InvalidOperationException($"{change.Path}: {deletionError.MessageWithoutTerminator}");
                    if (!await CreateDirectoryAsync(change.Path.Path, cancellationToken).ConfigureAwait(false))
                    {
                        var pathInfo = await GetPathKindAsync(change.Path.Path, cancellationToken).ConfigureAwait(false);
                        if (pathInfo != FilePathKind.Directory)
                            throw new InvalidOperationException(
                                $"Failed to apply directory creation at '{change.Path}'.");
                    }
                    break;
                case TreeChangeKind.FileCreated:
                case TreeChangeKind.FileModified:
                    if (!await ApplyDiffContentAsync(change, cancellationToken).ConfigureAwait(false))
                        throw new InvalidOperationException(
                            $"Failed to apply file change at '{change.Path}'.");
                    break;
                case TreeChangeKind.FileDeleted:
                case TreeChangeKind.DirectoryDeleted:
                    // Replay onto a changed source may find that the deletion is already satisfied.
                    if (await DeleteFileAsync(change.Path.Path, cancellationToken).ConfigureAwait(false) is not { } error
                        || error.Kind == OperationErrorKind.NotFound)
                        break;
                    if (error.Kind == OperationErrorKind.IsDirectory
                        && await DeleteDirectoryAsync(change.Path.Path, cancellationToken).ConfigureAwait(false))
                        break;
                    var message = $"{change.Path}: {error.MessageWithoutTerminator}";
                    if (error.Kind == OperationErrorKind.PermissionDenied)
                        throw new PermissionDeniedException(message);
                    throw new InvalidOperationException(message);
                default:
                    throw new InvalidOperationException("Unsupported tree change kind.");
            }
        }
    }

    /// <summary>
    /// Applies a diff content entry while enforcing content-source invariants.
    /// </summary>
    /// <param name="change">The file change to apply.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    private async Task<bool> ApplyDiffContentAsync(DiffTreeChange change, CancellationToken cancellationToken)
    {
        var contentSource = await NormalizeAsync(change.ContentSource).ConfigureAwait(false);
        if (contentSource == null)
            return true;

        return await SetFileContentAsync(change.Path.Path, contentSource.Value, null, cancellationToken).ConfigureAwait(false);

        async ValueTask<FileContentSource?> NormalizeAsync(DiffContentSource diffSource)
        {
            switch (diffSource.Kind)
            {
                case DiffContentSourceKind.None:
                    return FileContentSource.FromInline(ReadOnlyMemory<byte>.Empty);
                case DiffContentSourceKind.Inline:
                    return FileContentSource.FromInline(diffSource.InlineContent, diffSource.Blob);
                case DiffContentSourceKind.Blob:
                    return diffSource.Blob == null
                        ? null
                        : FileContentSource.FromBlob(diffSource.Blob, diffSource.ContentSize);
                case DiffContentSourceKind.InitialPath:
                    var (found, initialContent, _) = await TryGetSourceFileContentAsync(
                        diffSource.InitialPath, cancellationToken).ConfigureAwait(false);
                    if (found)
                        return ToContentSource(initialContent, diffSource.InitialPath);
                    if (diffSource.HasInlineContent)
                        return FileContentSource.FromInline(diffSource.InlineContent, diffSource.Blob);
                    return diffSource.Blob == null
                        ? null
                        : FileContentSource.FromBlob(diffSource.Blob, diffSource.ContentSize);
                default:
                    return null;
            }
        }
    }
}
