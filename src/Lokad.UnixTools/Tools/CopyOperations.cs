using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

/// <summary>Copy traversal, plus lookup and failure reporting shared with mv.</summary>
internal sealed class CopyOperations(IShellHost host, ShellDiagnosticWriter diagnostics, string commandName)
{
    /// <summary>Returns null after reporting a lookup failure; Missing is a successful lookup.</summary>
    public async Task<FilePathKind?> TryGetPathKindAsync(ResolvedPath path, CancellationToken cancellationToken)
    {
        var infos = await host.ResolvePathsAsync([path.Lookup], FilePathInfoRequest.KindOnly, FileSnapshotRequest.None, cancellationToken)
            .ConfigureAwait(false);
        if (infos[0].Error is { } error)
        {
            await ReportPathErrorAsync(path, error, cancellationToken).ConfigureAwait(false);
            return null;
        }
        return infos[0].Info.Kind;
    }

    public ValueTask<DescriptorWriteResult> ReportPathErrorAsync(
        ResolvedPath path, OperationError error, CancellationToken cancellationToken) =>
        diagnostics.WriteAsync(ShellToolErrors.FormatPathError(commandName, path.Display, error), cancellationToken);

    /// <summary>Checks an existing directory, including operands ending in '.' or '..'.</summary>
    public async Task<bool> CheckMutationDirectoryAsync(ResolvedPath path, CancellationToken cancellationToken)
    {
        var lookup = path.Lookup.Path.TrimEnd('/');
        if (!lookup.Contains("/../", StringComparison.Ordinal) && !lookup.EndsWith("/..", StringComparison.Ordinal))
            return true;
        if (await PathResolution.CheckDirectoryIdentityAsync(host, path.Lookup, path.Absolute, cancellationToken)
                .ConfigureAwait(false) is not { } error)
            return true;
        await ReportPathErrorAsync(path, error, cancellationToken).ConfigureAwait(false);
        return false;
    }

    public async Task<bool> CopyFileAsync(
        ResolvedPath source, ResolvedPath destination, bool noClobber, CancellationToken cancellationToken)
    {
        if (noClobber)
        {
            var kind = await TryGetPathKindAsync(destination, cancellationToken).ConfigureAwait(false);
            if (kind == null)
                return false;
            if (kind == FilePathKind.File)
                return true;
            // Preserve the command's known directory conflict; the host also protects late arrivals.
            if (kind == FilePathKind.Directory)
            {
                await ReportPathErrorAsync(destination,
                    new OperationError("Is a directory\n") { Kind = OperationErrorKind.IsDirectory }, cancellationToken)
                    .ConfigureAwait(false);
                return false;
            }
        }

        var error = await host.CopyFileAsync(source.Lookup, destination.Lookup,
            noClobber ? FileOverwriteMode.RequireNewDestination : FileOverwriteMode.ReplaceExisting,
            cancellationToken).ConfigureAwait(false);
        if (noClobber && error is { Operand: FileTransferOperand.Destination, Error.Kind: OperationErrorKind.AlreadyExists })
            return true;
        if (error is { } failure)
        {
            await diagnostics.WriteAsync(
                ShellToolErrors.FormatTransferError(commandName, source.Display, destination.Display, failure),
                cancellationToken).ConfigureAwait(false);
            return false;
        }
        return true;
    }

    public async Task<bool> CopyDirectoryAsync(
        ResolvedPath source, ResolvedPath destination, bool noClobber, CancellationToken cancellationToken)
    {
        // Recursive callers still use canonical paths to reject source subtrees.
        // Keep '..' resolution consistent with those checks before creating destinations.
        var valid = destination.Lookup.HasFinalDotComponent
            ? await CheckMutationDirectoryAsync(destination, cancellationToken).ConfigureAwait(false)
            : await CheckMutationPathAsync(destination, cancellationToken).ConfigureAwait(false);
        if (!valid)
            return false;
        // A partial enumeration cannot establish a recursive copy. Check it before
        // creating this destination or copying any child of the affected directory.
        var listing = await host.ListDirectoryAsync(source.Lookup, cancellationToken).ConfigureAwait(false);
        if (listing.Error is { } error)
        {
            await ReportPathErrorAsync(source, error, cancellationToken).ConfigureAwait(false);
            return false;
        }

        var creation = await host.CreateDirectoryAsync(destination.Lookup, cancellationToken).ConfigureAwait(false);
        if (creation is DirectoryCreationResult.Failed failure)
        {
            await ReportPathErrorAsync(destination, failure.Error, cancellationToken).ConfigureAwait(false);
            return false;
        }

        var success = true;
        foreach (var entry in listing.Entries)
        {
            var childSource = source.Child(entry.Name);
            var childDestination = destination.Child(entry.Name);
            var copied = entry.IsDirectory
                ? await CopyDirectoryAsync(childSource, childDestination, noClobber, cancellationToken).ConfigureAwait(false)
                : await CopyFileAsync(childSource, childDestination, noClobber, cancellationToken).ConfigureAwait(false);
            success &= copied;
        }
        return success;

        // Copy recursion still uses canonical paths. Renames leave traversal to the host.
        async Task<bool> CheckMutationPathAsync(ResolvedPath path, CancellationToken token)
        {
            if (await PathResolution.CheckMutationParentAsync(host, path.Lookup, path.Absolute, token)
                    .ConfigureAwait(false) is not { } error)
                return true;
            await ReportPathErrorAsync(path, error, token).ConfigureAwait(false);
            return false;
        }
    }
}
