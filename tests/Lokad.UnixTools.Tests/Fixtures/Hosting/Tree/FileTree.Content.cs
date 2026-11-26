using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Lokad.ContentAddr;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting.Tree;

namespace Lokad.UnixTools.Tree;

public sealed partial class FileTree
{
    /// <summary>Shares source, overlay, and copy resolution between reads and content publication.</summary>
    private async ValueTask<FileTreeContentHandle?> ResolveReadContentAsync(
        string path, DeltaFile? delta, CancellationToken cancellationToken)
    {
        if (delta != null)
        {
            var content = GetContentSource(delta);
            if (GetStoredReadContent(content) is { } stored)
                return stored;
            if (content.Kind != FileContentSourceKind.InitialPath)
                return null;
            path = content.InitialPath;
        }

        var (found, source, _) = await TryGetSourceFileHandleAsync(path, cancellationToken).ConfigureAwait(false);
        return found ? source : null;
    }

    /// <summary>Captures already-owned storage without resolving an initial path or loading a lazy source.</summary>
    private static FileTreeContentHandle? GetStoredReadContent(FileContentSource content) =>
        content.HasInlineContent || content.Blob != null
            ? new FileTreeContentHandle(content.ContentSize,
                content.HasInlineContent ? content.InlineContent : (ReadOnlyMemory<byte>?)null, content.Blob)
            : null;

    /// <summary>Copies deferred bytes to the store, preserving the first failure through owned cleanup.</summary>
    private async ValueTask<FileTreeContentHandle> MaterializeContentAsync(
        string sourcePath, FileTreeContentHandle content, CancellationToken cancellationToken)
    {
        if (content.HasInMemory || content.HasBlob || content.Reference is not { } reference)
            return content;

        var stream = await reference.TryOpenReadAsync(cancellationToken).ConfigureAwait(false);
        FileTreeContentHandle materialized;
        var retrievalSucceeded = false;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (stream == null)
                throw new FileContentUnavailableException(sourcePath);

            var writer = _store.StartWriting();
            var copySucceeded = false;
            try
            {
                // Own writer cleanup so disposal cannot replace an earlier read or commit failure.
                // CopyToAsync awaits each write, so cleanup cannot race an outstanding copy operation.
                using var output = new CASStream(writer, commit: false);
                await stream.CopyToAsync(output, 4 * 1024 * 1024, cancellationToken).ConfigureAwait(false);
                var written = await writer.CommitAsync(cancellationToken).ConfigureAwait(false);
                if (content.Size is { } size && written.Size != size)
                    throw new IOException("File content length does not match the selected version.");
                materialized = content.WithBlob(_store[written.Hash], written.Size);
                copySucceeded = true;
            }
            finally
            {
                try { writer.Dispose(); }
                catch when (!copySucceeded) { /* Preserve the copy failure. */ }
            }
            retrievalSucceeded = true;
        }
        finally
        {
            try
            {
                if (stream != null)
                    await stream.DisposeAsync().ConfigureAwait(false);
            }
            catch when (!retrievalSucceeded) { /* Preserve the copy or writer-cleanup failure. */ }
        }

        // A failed close must not turn a failed retrieval into a cached success on retry.
        if (TryResolveSourceFile(sourcePath, out var file)
            && file != null && ReferenceEquals(file.Content?.Reference, reference))
            file.Content = materialized;
        return materialized;
    }

    /// <summary>Converts bytes or a stored blob into a replayable diff reference.</summary>
    private static FileContentSource ToContentSource(FileTreeContentHandle content, string? initialPath)
    {
        if (content.Blob is { } blob && content.Size is { } size)
            return initialPath == null
                ? FileContentSource.FromBlob(blob, size)
                : FileContentSource.FromInitialPath(initialPath, size, blob);
        if (content.InMemory is { } bytes)
            return initialPath == null
                ? FileContentSource.FromInline(bytes)
                : FileContentSource.FromInitialPathWithInline(initialPath, bytes);
        throw new InvalidOperationException("Content must be materialized before publication.");
    }
}
