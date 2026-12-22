using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Helpers;

/// <summary>Metadata and a content capture result selected by the same lookup or listing.</summary>
internal readonly record struct FileTreeEntry(
    ShellPath Path,
    FilePathLookup Lookup,
    bool IsDirectory,
    FileMetadata Metadata,
    FileSnapshotResult Captured);

internal enum FileTreeOrder { Host, Name }
internal enum FileTreeVisit { Continue, SkipChildren, Stop }

/// <summary> Walks virtual filesystem trees through <see cref="IShellHost"/> operations in pre-order. </summary>
internal static class FileTreeWalker
{
    public static Task<bool> WalkAsync(
        IShellHost host,
        IReadOnlyList<ResolvedPath> roots,
        Func<ResolvedPath, FileTreeEntry, Task<FileTreeVisit>> onEntry,
        Func<ResolvedPath, OperationError, Task<bool>> onMissingOperand,
        Func<ResolvedPath, OperationError, Task<bool>> continueAfterError,
        FileSizeRequest sizeRequest,
        CancellationToken cancellationToken) =>
        WalkAsync(host, roots, onEntry, onMissingOperand, continueAfterError, sizeRequest, FileTreeOrder.Host, cancellationToken);

    public static async Task<bool> WalkAsync(
        IShellHost host,
        IReadOnlyList<ResolvedPath> roots,
        Func<ResolvedPath, FileTreeEntry, Task<FileTreeVisit>> onEntry,
        Func<ResolvedPath, OperationError, Task<bool>> onMissingOperand,
        Func<ResolvedPath, OperationError, Task<bool>> continueAfterError,
        FileSizeRequest sizeRequest,
        FileTreeOrder order,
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
            if (listed is not { } resolved)
            {
                var request = sizeRequest == FileSizeRequest.Exact
                    ? FilePathInfoRequest.MetadataWithExactSize : FilePathInfoRequest.Metadata;
                var result = (await host.ResolvePathsAsync([path.Lookup], request, FileSnapshotRequest.Capture,
                    cancellationToken).ConfigureAwait(false))[0];
                if (result.Error != null || result.Info.Kind == FilePathKind.Missing)
                {
                    var failure = result.Error ?? new OperationError("Cannot stat\n") { Kind = OperationErrorKind.NotFound };
                    // A disappearing child or failed listing is an I/O failure,
                    // even when an unmatched explicit operand may be skipped.
                    var report = path.Lookup == root.Lookup && failure.Kind == OperationErrorKind.NotFound
                        ? onMissingOperand : continueAfterError;
                    return await report(path, failure).ConfigureAwait(false);
                }
                var info = result.Info;
                resolved = new FileTreeEntry(path.Absolute, path.Lookup, info.Kind == FilePathKind.Directory, info.Metadata,
                    result.File ?? throw new InvalidOperationException("The host did not return the requested snapshot result."));
            }

            var visit = await onEntry(root, resolved).ConfigureAwait(false);
            if (visit == FileTreeVisit.Stop)
                return false;
            if (visit == FileTreeVisit.SkipChildren || !resolved.IsDirectory)
                return true;

            var listing = await host.ListDirectoryAsync(path.Lookup, DirectoryMetadataRequest.Available, DirectorySnapshotRequest.CaptureAvailable,
                path.Absolute == root.Absolute ? DirectoryAccessPattern.RecursiveTraversal : DirectoryAccessPattern.SingleDirectory,
                cancellationToken).ConfigureAwait(false);
            if (listing.Error is { } error)
                return await continueAfterError(path, error).ConfigureAwait(false);
            // Order indices so snapshots and parallel metadata always follow their names.
            using var memory = order == FileTreeOrder.Name && listing.Entries.Count > 1
                ? host.MemoryBudget.CreateScope() : null;
            List<(int Index, ReadOnlyMemory<byte> Name)>? sorted = null;
            if (memory != null)
            {
                memory.Reserve(128L + 64L * listing.Entries.Count);
                sorted = new(listing.Entries.Count);
                for (var i = 0; i < listing.Entries.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var name = listing.Entries[i].Name;
                    memory.Reserve(3L * name.Length);
                    sorted.Add((i, Encoding.UTF8.GetBytes(name)));
                }
                sorted.SortWithCancellation(static (left, right) => left.Name.Span.SequenceCompareTo(right.Name.Span),
                    cancellationToken);
            }

            for (var position = 0; position < listing.Entries.Count; position++)
            {
                var index = sorted == null ? position : sorted[position].Index;
                var entry = listing.Entries[index];
                if (entry.IsDot)
                    continue;
                if (!path.TryChild(entry.Name, out var child))
                {
                    if (!await continueAfterError(path, DirectoryEntry.InvalidName).ConfigureAwait(false))
                        return false;
                    continue;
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
