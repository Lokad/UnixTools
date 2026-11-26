using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Lokad.UnixTools.Tree;

/// <summary>
/// Exposes a fixed <see cref="FileTreeSourceResponse"/> as an <see cref="IFileTreeSource"/>.
/// </summary>
public sealed class StaticFileTreeSource(FileTreeSourceResponse response) : IFileTreeSource
{
    private readonly FileTreeSourceResponse _response = response;

    public ValueTask<FileTreeSourceResponse> LoadAsync(
        IReadOnlyList<string> paths,
        Lokad.UnixTools.Hosting.Memory.IMemoryBudget responseMemory,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(paths.Count == 0
            ? new FileTreeSourceResponse(Array.Empty<FileTreeSourceTree>())
            : _response);
    }

    public ValueTask<FileTreeSourceResponse> PrepareRecursiveTraversalAsync(
        IReadOnlyList<string> paths,
        Lokad.UnixTools.Hosting.Memory.IMemoryBudget responseMemory,
        CancellationToken cancellationToken) =>
        LoadAsync(paths, responseMemory, cancellationToken);
}
