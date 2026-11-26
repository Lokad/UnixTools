using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tree;

public sealed partial class FileTree
{
    // This provider has no links. Keep normalization and directory checkpoints inside the tree gate.
    private (ShellPath Path, IReadOnlyList<ShellPath> RequiredDirectories)[] ResolvePathLookups(
        IReadOnlyList<FilePathLookup> paths, HashSet<string> unloaded, CancellationToken cancellationToken)
    {
        var resolved = new (ShellPath Path, IReadOnlyList<ShellPath> RequiredDirectories)[paths.Count];
        for (var index = 0; index < paths.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            resolved[index] = paths[index].ResolveWithoutSymbolicLinks();
            foreach (var directory in resolved[index].RequiredDirectories)
                if (!directory.IsRoot && !TryResolveLoadedSourceNode(directory.Path, out _))
                    unloaded.Add(directory.Path);
        }
        return resolved;
    }

    /// <summary>Validates discarded traversal components while the caller holds the tree gate.</summary>
    internal Task<OperationError?> CheckTraversalAsync(
        IReadOnlyList<ShellPath> directories, bool nullDeviceIsFile, CancellationToken cancellationToken) =>
        CheckTraversalAsync(directories, nullDeviceIsFile,
            (path, token) => GetPathKindAsync(path, token).AsTask(), cancellationToken);

    private static async Task<OperationError?> CheckTraversalAsync(
        IReadOnlyList<ShellPath> directories, bool nullDeviceIsFile,
        Func<string, CancellationToken, Task<FilePathKind>> getKind, CancellationToken cancellationToken)
    {
        foreach (var directory in directories)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (directory.IsRoot)
                continue;
            // File opens and listings cannot traverse the empty device, even if the source has a
            // directory there. Include descendants so pruning an ancestor check is safe.
            var kind = nullDeviceIsFile && FileDescriptor.DevNullPath.IsEqualToOrParentOf(directory)
                ? FilePathKind.File : await getKind(directory.Path, cancellationToken).ConfigureAwait(false);
            if (kind == FilePathKind.Directory)
                continue;
            return kind == FilePathKind.Missing
                ? await MissingPathErrorAsync(directory.Path, "No such file or directory\n", getKind, cancellationToken).ConfigureAwait(false)
                : new OperationError("Not a directory\n") { Kind = OperationErrorKind.NotDirectory };
        }
        return null;
    }
}
