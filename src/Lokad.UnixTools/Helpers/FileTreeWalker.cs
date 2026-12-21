using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Helpers;

/// <summary>Metadata and a content capture result selected by the same lookup or listing.</summary>
internal readonly record struct FileTreeEntry(
    ShellPath Path,
    FilePathLookup Lookup,
    bool IsDirectory,
    FileMetadata Metadata,
    FileSnapshotResult Captured)
{
    /// <summary>Resolves an archive input, returning null for an absent path.</summary>
    public static async Task<FileTreeEntry?> ResolveAsync(
        IShellHost host, ResolvedPath path, FileSizeRequest sizeRequest, CancellationToken cancellationToken)
    {
        var result = (await host.ResolvePathsAsync([path.Lookup], sizeRequest == FileSizeRequest.Exact
            ? FilePathInfoRequest.MetadataWithExactSize : FilePathInfoRequest.Metadata,
            FileSnapshotRequest.Capture, cancellationToken).ConfigureAwait(false))[0];
        if (result.Error is { } error)
            throw new ShellPathInfoException(path.Lookup, error);
        var info = result.Info;
        if (info.Kind == FilePathKind.Missing)
            return null;
        return new FileTreeEntry(path.Absolute, path.Lookup, info.Kind == FilePathKind.Directory, info.Metadata,
            result.File ?? throw new InvalidOperationException("The host did not return the requested snapshot result."));
    }
}

/// <summary> Walks virtual filesystem trees through <see cref="IShellHost"/> operations in pre-order. </summary>
internal static class FileTreeWalker
{
    public static async Task<bool> WalkAsync(
        IShellHost host,
        IReadOnlyList<ResolvedPath> roots,
        Func<ResolvedPath, FileTreeEntry, Task<bool>> onEntry,
        Func<ShellPath, OperationError, Task> onError,
        FileSizeRequest sizeRequest,
        CancellationToken cancellationToken)
    {
        foreach (var root in roots)
        {
            if (!await WalkEntryAsync(root, root, listed: null)
                    .ConfigureAwait(false))
                return false;
        }

        return true;

        async Task<bool> WalkEntryAsync(ResolvedPath path, ResolvedPath root, FileTreeEntry? listed)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((listed ?? await FileTreeEntry.ResolveAsync(host, path, sizeRequest, cancellationToken).ConfigureAwait(false)) is not { } resolved)
            {
                await onError(path.Absolute, new OperationError("Cannot stat\n")).ConfigureAwait(false);
                return false;
            }

            if (!await onEntry(root, resolved).ConfigureAwait(false))
                return false;

            if (!resolved.IsDirectory)
                return true;

            var listing = await host.ListDirectoryAsync(path.Lookup, DirectoryMetadataRequest.Available, DirectorySnapshotRequest.CaptureAvailable,
                path.Absolute == root.Absolute ? DirectoryAccessPattern.RecursiveTraversal : DirectoryAccessPattern.SingleDirectory,
                cancellationToken).ConfigureAwait(false);
            if (listing.Error is { } error)
            {
                await onError(path.Absolute, error).ConfigureAwait(false);
                return false;
            }
            for (var index = 0; index < listing.Entries.Count; index++)
            {
                var entry = listing.Entries[index];
                if (entry.IsDot)
                    continue;
                if (!path.TryChild(entry.Name, out var child))
                {
                    await onError(path.Absolute, DirectoryEntry.InvalidName).ConfigureAwait(false);
                    return false;
                }
                FileTreeEntry? known = null;
                if (listing.Metadata?[index] is { } metadata && (sizeRequest == FileSizeRequest.KnownOnly || metadata.Size.HasValue))
                {
                    var captured = entry.Kind switch
                    {
                        FilePathKind.Directory => FileSnapshotResult.NotFile(FilePathKind.Directory),
                        FilePathKind.File when entry.Snapshot is { } snapshot => FileSnapshotResult.Success(snapshot),
                        _ => null
                    };
                    if (captured is not null)
                        known = new FileTreeEntry(child.Absolute, child.Lookup, entry.IsDirectory, metadata, captured);
                }
                // Missing information and followed links need a fresh pair, never a mixture of versions.
                if (!await WalkEntryAsync(child, root, known).ConfigureAwait(false))
                    return false;
            }

            return true;
        }
    }
}
