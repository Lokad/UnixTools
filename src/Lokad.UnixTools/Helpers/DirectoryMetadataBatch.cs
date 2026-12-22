using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Helpers;

/// <summary>Resolves missing metadata or sizes within a bounded run of entries in traversal order.</summary>
internal static class DirectoryMetadataBatch
{
    public static async Task<IReadOnlyDictionary<int, FilePathResolutionResult>> ResolveAsync(
        IShellHost host, ResolvedPath directory, DirectoryListingResult listing,
        IReadOnlyList<int>? order, int start, bool followLinks, FilePathInfoRequest request,
        CancellationToken cancellationToken)
    {
        var indices = new List<int>();
        var paths = new List<FilePathLookup>();
        var end = start + Math.Min(256, (order?.Count ?? listing.Entries.Count) - start);
        for (var offset = start; offset < end; offset++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var index = order?[offset] ?? offset;
            var entry = listing.Entries[index];
            // Visit a subtree before resolving sizes of its following siblings.
            // A directory requiring its own size is resolved alone.
            if (offset != start && (entry.IsDirectory || followLinks && entry.Kind == FilePathKind.SymbolicLink))
                break;
            if ((listing.Metadata?[index] is not { } metadata
                    || request == FilePathInfoRequest.MetadataWithExactSize && !metadata.Size.HasValue)
                && directory.TryChild(entry.Name, FileLinkFollowing.NoFollow, out var child))
            {
                indices.Add(index);
                paths.Add(child.Lookup);
            }
            if (entry.IsDirectory)
                break;
        }

        var results = await host.ResolvePathsAsync(paths, request,
            FileSnapshotRequest.None, cancellationToken).ConfigureAwait(false);
        var byIndex = new Dictionary<int, FilePathResolutionResult>(indices.Count);
        for (var index = 0; index < indices.Count; index++)
            byIndex.Add(indices[index], results[index]);
        return byIndex;
    }
}
