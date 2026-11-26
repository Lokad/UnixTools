using System;
using System.Threading;
using System.Threading.Tasks;

namespace Lokad.UnixTools.Tree;

/// <summary>
/// Serializes access to a mutable <see cref="FileTree"/> while allowing descriptor I/O to remain concurrent.
/// </summary>
internal sealed class FileTreeAccess(FileTree fileTree)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public FileTree FileTree { get; } = fileTree;

    public async Task<T> ExecuteAsync<T>(Func<Task<T>> operation, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await operation().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }
}
