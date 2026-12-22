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
    FilePathInfo Info,
    FileSnapshotResult Captured)
{
    public bool IsDirectory => Info.Kind == FilePathKind.Directory;
    public FileMetadata Metadata => Info.Metadata;

    internal static FileTreeEntry FromResolution(ResolvedPath path, FilePathResolutionResult result) =>
        new(path.Absolute, path.Lookup, result.Info,
            result.File ?? throw new InvalidOperationException("The host did not return the requested snapshot result."));
}

internal enum FileTreeOrder { Host, Name, NameIgnoreCase, ReverseNameIgnoreCase }
internal sealed class FileTreeVisit
{
    internal static readonly FileTreeVisit Continue = new();
    internal static readonly FileTreeVisit SkipChildren = new();
    internal static readonly FileTreeVisit Stop = new();

    // A selected child already has a paired capture and metadata. Reuse it,
    // without listing the rest of the directory or resolving the child again.
    internal static FileTreeVisit Only(ResolvedPath path, FilePathResolutionResult result) =>
        new() { Selected = (path, FileTreeEntry.FromResolution(path, result)) };

    internal (ResolvedPath Path, FileTreeEntry Entry)? Selected { get; private init; }
    private FileTreeVisit() { }
}

/// <summary> Walks virtual filesystem trees through <see cref="IShellHost"/> operations in pre-order. </summary>
internal static class FileTreeWalker
{
    public static Task<bool> WalkAsync(
        IShellHost host,
        IEnumerable<ResolvedPath> roots,
        Func<ResolvedPath, FileTreeEntry, Task<FileTreeVisit>> onEntry,
        Func<ResolvedPath, OperationError, Task<bool>> onMissingOperand,
        Func<ResolvedPath, OperationError, Task<bool>> continueAfterError,
        FileSizeRequest sizeRequest,
        CancellationToken cancellationToken) =>
        WalkAsync(host, roots, (root, _, entry) => onEntry(root, entry), onMissingOperand, continueAfterError,
            sizeRequest, FileTreeOrder.Host, cancellationToken);

    public static async Task<bool> WalkAsync(
        IShellHost host,
        IEnumerable<ResolvedPath> roots,
        Func<ResolvedPath, ResolvedPath, FileTreeEntry, Task<FileTreeVisit>> onEntry,
        Func<ResolvedPath, OperationError, Task<bool>> onMissingOperand,
        Func<ResolvedPath, OperationError, Task<bool>> continueAfterError,
        FileSizeRequest sizeRequest,
        FileTreeOrder order,
        CancellationToken cancellationToken)
    {
        foreach (var root in roots)
        {
            if (!await WalkRootAsync(host, root, null, FileLinkFollowing.Follow, onEntry, onMissingOperand,
                    continueAfterError, sizeRequest, order, cancellationToken).ConfigureAwait(false))
                return false;
        }
        return true;
    }

    /// <summary>Walks a directory already inspected by its caller. Never follow
    /// descendant links or open special files during a physical traversal.</summary>
    internal static Task<bool> WalkPhysicalAsync(IShellHost host, ResolvedPath root,
        FilePathResolutionResult resolved, Func<ResolvedPath, FileTreeEntry, Task<FileTreeVisit>> visit,
        Func<ResolvedPath, OperationError, Task<bool>> onError, FileTreeOrder order, CancellationToken token) =>
        WalkRootAsync(host, root, FileTreeEntry.FromResolution(root, resolved), FileLinkFollowing.NoFollow,
            (_, path, entry) => visit(path, entry), onError, onError, FileSizeRequest.KnownOnly, order, token);

    private static Task<bool> WalkRootAsync(
        IShellHost host, ResolvedPath root, FileTreeEntry? initial, FileLinkFollowing links,
        Func<ResolvedPath, ResolvedPath, FileTreeEntry, Task<FileTreeVisit>> onEntry,
        Func<ResolvedPath, OperationError, Task<bool>> onMissingOperand,
        Func<ResolvedPath, OperationError, Task<bool>> continueAfterError,
        FileSizeRequest sizeRequest, FileTreeOrder order, CancellationToken cancellationToken)
    {
        return WalkEntryAsync(root, initial);

        async Task<bool> WalkEntryAsync(ResolvedPath path, FileTreeEntry? listed)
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
                resolved = FileTreeEntry.FromResolution(path, result);
            }

            var visit = await onEntry(root, path, resolved).ConfigureAwait(false);
            if (visit == FileTreeVisit.Stop)
                return false;
            if (visit == FileTreeVisit.SkipChildren || !resolved.IsDirectory)
                return true;

            if (visit.Selected is { } selected)
                return await WalkEntryAsync(selected.Path, selected.Entry).ConfigureAwait(false);

            var listing = await host.ListDirectoryAsync(path.Lookup, DirectoryMetadataRequest.Available, DirectorySnapshotRequest.CaptureAvailable,
                path.Absolute == root.Absolute ? DirectoryAccessPattern.RecursiveTraversal : DirectoryAccessPattern.SingleDirectory,
                cancellationToken).ConfigureAwait(false);
            if (listing.Error is { } error)
                return await continueAfterError(path, error).ConfigureAwait(false);
            // Order indices so snapshots and parallel metadata always follow their names.
            using var memory = order != FileTreeOrder.Host && listing.Entries.Count > 1
                ? host.MemoryBudget.CreateScope() : null;
            List<(int Index, ReadOnlyMemory<byte> Name)>? sorted = null;
            if (memory != null)
            {
                memory.Reserve(128L + 64L * listing.Entries.Count);
                sorted = new(listing.Entries.Count);
                for (var i = 0; i < listing.Entries.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var name = listing.Entries[i].Name ?? string.Empty;
                    memory.Reserve(3L * name.Length);
                    sorted.Add((i, Encoding.UTF8.GetBytes(name)));
                }
                sorted.SortWithCancellation((left, right) =>
                {
                    if (order == FileTreeOrder.Name)
                        return left.Name.Span.SequenceCompareTo(right.Name.Span);
                    var compared = ByteMemoryComparer.CompareAsciiIgnoreCase(left.Name.Span, right.Name.Span);
                    if (compared == 0)
                        return left.Index.CompareTo(right.Index);
                    return order == FileTreeOrder.ReverseNameIgnoreCase ? -compared : compared;
                }, cancellationToken);
            }

            for (var position = 0; position < listing.Entries.Count; position++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var index = sorted == null ? position : sorted[position].Index;
                var entry = listing.Entries[index];
                if (entry.IsDot)
                    continue;
                if (!path.TryChild(entry.Name, links, out var child))
                {
                    if (!await continueAfterError(path, DirectoryEntry.InvalidName).ConfigureAwait(false))
                        return false;
                    continue;
                }
                FileTreeEntry? known = null;
                if (links == FileLinkFollowing.NoFollow && entry.Kind is not (FilePathKind.Directory or FilePathKind.File))
                    known = new FileTreeEntry(child.Absolute, child.Lookup, FilePathInfo.FromKind(entry.Kind),
                        FileSnapshotResult.NotFile(entry.Kind));
                else if (listing.Metadata?[index] is { } metadata && (sizeRequest == FileSizeRequest.KnownOnly || metadata.Size.HasValue))
                {
                    var captured = entry.Kind switch
                    {
                        FilePathKind.Directory => FileSnapshotResult.NotFile(FilePathKind.Directory),
                        FilePathKind.File when entry.Snapshot is { } snapshot => FileSnapshotResult.Success(snapshot),
                        _ => null
                    };
                    if (captured is not null)
                        known = new FileTreeEntry(child.Absolute, child.Lookup, new FilePathInfo(entry.Kind, metadata), captured);
                }
                // Missing information and followed links need a fresh pair, never a mixture of versions.
                if (!await WalkEntryAsync(child, known).ConfigureAwait(false))
                    return false;
            }

            return true;
        }
    }
}
