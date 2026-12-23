using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

/// <summary>Exclusively claims a sibling for a later rename. The caller owns a
/// successful descriptor and must remove the sibling if publication fails.</summary>
internal readonly record struct TemporaryOutput(ResolvedPath Path, FileOpenResult Opened)
{
    internal static Task<TemporaryOutput> CreateAsync(IShellHost host, ResolvedPath target,
        string suffix, CancellationToken token) => CreateAsync(host, target, suffix, static _ => false, token);

    internal static async Task<TemporaryOutput> CreateAsync(IShellHost host, ResolvedPath target,
        string suffix, Func<ShellPath, bool> reserved, CancellationToken token)
    {
        if (target.Absolute.Parent is { } parent && !target.Lookup.Path.EndsWith('/') && !target.Lookup.HasFinalDotComponent)
        {
            for (var index = 0; index < 32; index++)
            {
                token.ThrowIfCancellationRequested();
                var extension = index == 0 ? suffix : $"{suffix}.{index}";
                // Append to the original traversal as well as the lexical name. A link
                // followed by ".." can put the actual parent in another directory.
                if (parent.TryChild(target.Absolute.FileName + extension) is not { } path ||
                    !RawShellPath.TryParse(target.Lookup.Path + extension, out var raw) ||
                    !PathResolution.FitsPathLimits("/", raw.Raw))
                    break;
                if (reserved(path))
                    continue;
                var lookup = new FilePathLookup(raw, ShellPath.Root, FileLinkFollowing.NoFollow);
                var opened = await host.OpenWritableFileAsync(lookup,
                    WritableFileOpenMode.WriteTruncate, FileCreationMode.CreateNew, FileWriteRetention.ReleaseOnClose,
                    token).ConfigureAwait(false);
                if (opened.Error is not { Kind: OperationErrorKind.AlreadyExists })
                    return new TemporaryOutput(new ResolvedPath(target.Display, path, lookup), opened);
            }
        }
        return new TemporaryOutput(target, FileOpenResult.Failed(new OperationError("Cannot create temporary output\n")));
    }

    // Revalidate after closing the staging descriptor. The host cannot make
    // this check and the subsequent rename one atomic operation.
    internal static async Task<OperationError?> ValidateReplacementAsync(
        IShellHost host, FilePathLookup path, FileMetadata expected, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var current = (await host.ResolvePathsAsync([path], FilePathInfoRequest.Metadata, FileSnapshotRequest.None,
            token).ConfigureAwait(false))[0];
        if (current.Error is { } error)
            return error;
        if (current.Info.Kind == FilePathKind.File && current.Info.HasMetadata)
        {
            var actual = current.Info.Metadata;
            if (actual.Identity == expected.Identity && actual.ModifiedAt == expected.ModifiedAt &&
                actual.StatusChangedAt == expected.StatusChangedAt &&
                (expected.Size == null || actual.Size == expected.Size))
                return null;
        }
        return new OperationError("File changed before replacement\n");
    }

    internal async Task DiscardAsync(IShellHost host, ShellDiagnosticWriter diagnostics, string command, CancellationToken token)
    {
        try
        {
            var error = await host.DeleteFileAsync(Path.Lookup.EntryPath, CancellationToken.None).ConfigureAwait(false);
            if (error is { Kind: not OperationErrorKind.NotFound } failure)
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError(command, Utf8Text.Encode(Path.Lookup.Path),
                    failure), token).ConfigureAwait(false);
        }
        catch
        {
            // Cleanup cannot replace an earlier failure or cancellation.
        }
    }
}
