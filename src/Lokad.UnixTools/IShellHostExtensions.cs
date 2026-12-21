using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools;

/// <summary>Filesystem helpers for shell utility hosts.</summary>
public static class IShellHostExtensions
{
    /// <summary>
    /// Ensures that <paramref name="path"/> and all its ancestor directories exist,
    /// creating missing directories in traversal order. Earlier creations remain if a later step fails.
    /// </summary>
    /// <returns>Null on success; the first directory creation failure otherwise.</returns>
    public static async Task<OperationError?> EnsureDirectoryAsync(
        this IShellHost host,
        FilePathLookup path,
        CancellationToken cancel)
    {
        foreach (var current in path.CreationSteps())
        {
            cancel.ThrowIfCancellationRequested();
            if (await host.CreateDirectoryAsync(current, cancel).ConfigureAwait(false) is DirectoryCreationResult.Failed failure)
                return failure.Error;
        }
        return null;
    }

    /// <summary>Preserves the original traversal and applies the final link policy only at the leaf.</summary>
    internal static IEnumerable<FilePathLookup> CreationSteps(this FilePathLookup path)
    {
        var lastComponentEnd = path.Path.AsSpan().TrimEnd('/').Length;
        for (var index = 1; index < lastComponentEnd; index++)
        {
            if (path.Path[index] == '/' && path.Path[index - 1] != '/')
                yield return new FilePathLookup(RawShellPath.Parse(path.Path[..index]), ShellPath.Root, FileLinkFollowing.Follow);
        }
        yield return path;
    }
}
