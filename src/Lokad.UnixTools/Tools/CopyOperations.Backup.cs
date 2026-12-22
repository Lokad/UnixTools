using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

internal sealed partial class CopyOperations
{
    private async Task<ResolvedPath?> BackupAsync(BackupOptions backup, ResolvedPath source, FilePathInfo incoming,
        ResolvedPath destination, FilePathInfo existing, CancellationToken token)
    {
        if (destination.Absolute.IsRoot || destination.Lookup.HasFinalDotComponent ||
            source.Absolute.Equals(destination.Absolute) || SameIdentity(incoming, existing) ||
            incoming.Kind == FilePathKind.Directory && source.Absolute.IsParentOf(destination.Absolute) ||
            existing.Kind == FilePathKind.Directory && destination.Absolute.IsParentOf(source.Absolute))
            return await RejectAsync(destination, "unsafe backup destination\n").ConfigureAwait(false);
        if ((existing.Kind == FilePathKind.Directory) != (incoming.Kind == FilePathKind.Directory))
            return await RejectAsync(destination, "incompatible file types\n").ConfigureAwait(false);

        if (await PathResolution.CheckMutationParentAsync(host, destination.Lookup, destination.Absolute, token)
                .ConfigureAwait(false) is { } parentError)
        {
            await ReportPathErrorAsync(destination, parentError, token).ConfigureAwait(false);
            return null;
        }

        string? version = null;
        var path = destination.Lookup.Path.TrimEnd('/');
        if (backup.Mode != BackupMode.Simple)
        {
            var result = await BackupNames.FindVersionAsync(host, destination, backup.Mode, token).ConfigureAwait(false);
            if (result.Error is { } error)
            {
                await ReportPathErrorAsync(result.Parent, error, token).ConfigureAwait(false);
                return null;
            }
            version = result.Version;
        }

        // A losing exclusive rename can retry the next number. Bound retries in a busy directory.
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            if (version != null)
                version = BackupNames.Increment(version);
            var suffix = version == null ? backup.Suffix : ".~" + version + "~";
            if (suffix.Length > PathResolution.MaximumPathCharacters - path.Length ||
                !PathResolution.TryResolveArgument(path + suffix, ShellPath.Root, out var sibling))
                return await RejectAsync(destination, PathResolution.PathLimitMessage + "\n").ConfigureAwait(false);
            sibling = sibling.WithLinkFollowing(FileLinkFollowing.NoFollow).WithDisplay(
                Utf8Text.Encode(Utf8Text.Decode(destination.Display).TrimEnd('/') + suffix));
            if (version == null)
            {
                if (await TryGetPathInfoAsync(sibling, token).ConfigureAwait(false) is not { } previous)
                    return null;
                if (source.Absolute.Equals(sibling.Absolute) || SameIdentity(incoming, previous) ||
                    SameIdentity(existing, previous) || _written?.Contains(sibling.Absolute) == true)
                    return await RejectAsync(sibling, "backup would overwrite an input or output\n").ConfigureAwait(false);
                foreach (var operand in operands.Sources)
                    if (sibling.Absolute.IsEqualToOrParentOf(operand.Absolute))
                        return await RejectAsync(sibling, "backup would overwrite a source\n").ConfigureAwait(false);
            }

            var mode = version == null ? FileOverwriteMode.ReplaceExisting : FileOverwriteMode.RequireNewDestination;
            var failure = await host.RenameEntryAsync(destination.Lookup.EntryPath, sibling.Lookup.EntryPath, mode, token)
                .ConfigureAwait(false);
            if (failure == null)
                return sibling;
            if (version != null && attempt < 63 && failure is
                { Operand: FileTransferOperand.Destination, Error.Kind: OperationErrorKind.AlreadyExists })
                continue;
            await diagnostics.WriteAsync(ShellToolErrors.FormatTransferError(_commandName, destination.Display,
                sibling.Display, failure.Value), token).ConfigureAwait(false);
            return null;
        }

        async ValueTask<ResolvedPath?> RejectAsync(ResolvedPath operand, string message)
        {
            await ReportPathErrorAsync(operand, new OperationError(message), token).ConfigureAwait(false);
            return null;
        }

        static bool SameIdentity(FilePathInfo left, FilePathInfo right) =>
            left.HasMetadata && right.HasMetadata &&
            left.Metadata.Identity is { } id && id == right.Metadata.Identity;
    }

    // Undo the first rename only while the original slot remains free. A partial
    // write or a competing creator must leave the backup available for recovery.
    private async Task RestoreAsync(ResolvedPath backup, ResolvedPath destination)
    {
        var failure = await host.RenameEntryAsync(backup.Lookup.EntryPath, destination.Lookup.EntryPath,
            FileOverwriteMode.RequireNewDestination, CancellationToken.None).ConfigureAwait(false);
        if (failure is { } error)
            await diagnostics.WriteAsync(ShellToolErrors.FormatTransferError(_commandName, backup.Display,
                destination.Display, error with { Operand = FileTransferOperand.Operation }), CancellationToken.None).ConfigureAwait(false);
    }
}
