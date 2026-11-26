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
    /// <summary>Batches directory metadata loads and optionally captures already-loaded file versions.</summary>
    internal async Task<IReadOnlyList<DirectoryListingResult>> ListDirectoriesAsync(
        IReadOnlyList<FilePathLookup> paths,
        DirectoryMetadataRequest metadata,
        DirectoryAccessPattern accessPattern,
        Func<FileTreeContentHandle, FileSnapshot>? capture,
        CancellationToken cancellationToken)
    {
        var unloaded = new HashSet<string>(StringComparer.Ordinal);
        var resolved = ResolvePathLookups(paths, unloaded, cancellationToken);
        if (accessPattern == DirectoryAccessPattern.RecursiveTraversal && paths.Count > 0)
        {
            var roots = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (path, _) in resolved)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!FileDescriptor.DevNullPath.IsEqualToOrParentOf(path))
                    roots.Add(path.Path);
            }
            try
            {
                if (roots.Count > 0)
                    await PrepareRecursiveTraversalAsync([.. roots], cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is PermissionDeniedException or MissingPathException)
            {
                // Read-ahead may reach an inaccessible descendant. Only the requested listing determines failure.
                cancellationToken.ThrowIfCancellationRequested();
            }
        }

        foreach (var (path, _) in resolved)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!FileDescriptor.DevNullPath.IsEqualToOrParentOf(path) && !TryResolveLoadedSourceNode(path.Path, out _))
                unloaded.Add(path.Path);
        }
        if (unloaded.Count > 1)
        {
            try
            {
                await LoadSourcePathsAsync([.. unloaded], cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is PermissionDeniedException or MissingPathException)
            {
                // A source may reject a whole batch. Resolve paths separately to isolate expected failures.
            }
        }

        var results = new DirectoryListingResult[paths.Count];
        for (var i = 0; i < paths.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var (path, directories) = resolved[i];
                if (await CheckTraversalAsync(directories, nullDeviceIsFile: true, cancellationToken).ConfigureAwait(false) is { } error)
                {
                    results[i] = DirectoryListingResult.Failure(error);
                    continue;
                }
                if (FileDescriptor.DevNullPath.IsEqualToOrParentOf(path))
                {
                    results[i] = DirectoryListingResult.Failure(new OperationError("Not a directory\n") { Kind = OperationErrorKind.NotDirectory });
                    continue;
                }
                results[i] = (await ListDirectoryWithSourceAsync(path.Path, metadata, capture,
                    describeNullDevice: true, cancellationToken).ConfigureAwait(false)).Listing;
            }
            catch (Exception exception) when (exception is PermissionDeniedException or MissingPathException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                results[i] = DirectoryListingResult.Failure(OperationError.FromException(exception));
            }
        }
        return results;
    }
}
