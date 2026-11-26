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
        var lastComponentEnd = path.Path.TrimEnd('/').Length;
        for (var index = 1; index < lastComponentEnd; index++)
        {
            if (path.Path[index] != '/' || path.Path[index - 1] == '/') continue;
            var current = new FilePathLookup(RawShellPath.Parse(path.Path[..index]), ShellPath.Root, FileLinkFollowing.Follow);
            var result = await host.CreateDirectoryAsync(current, cancel).ConfigureAwait(false);
            if (result is DirectoryCreationResult.Failed failure)
                return failure.Error;
        }

        return await host.CreateDirectoryAsync(path, cancel).ConfigureAwait(false) is DirectoryCreationResult.Failed finalFailure
            ? finalFailure.Error : null;
    }

}
