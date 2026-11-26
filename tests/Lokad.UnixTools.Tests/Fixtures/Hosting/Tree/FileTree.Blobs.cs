using Lokad.ContentAddr;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tree;

public sealed partial class FileTree
{
    /// <summary>
    ///     Resolves the current file content for <paramref name="path"/> as a blob when possible.
    /// </summary>
    /// <remarks>
    ///     If the current content is not blob-backed, this method
    ///     materializes a blob from inline or initial content.
    /// </remarks>
    public async Task<IReadBlobRef?> TryGetBlobForPathAsync(
        ShellPath path,
        CancellationToken cancellationToken = default)
    {
        var p = path.Path;
        var (found, deltaFile) = await TryResolveFileAsync(p, cancellationToken).ConfigureAwait(false);
        if (!found)
            return null;

        var contentSource = await GetContentSourceAsync(p, deltaFile, cancellationToken).ConfigureAwait(false);

        if (contentSource.Blob != null)
            return contentSource.Blob;

        var forced = await TryGetForcedBlobSourceAsync(contentSource, cancellationToken).ConfigureAwait(false);
        return forced is { Kind: DiffContentSourceKind.Blob, Blob: { } blob }
            ? blob
            : null;
    }
}
