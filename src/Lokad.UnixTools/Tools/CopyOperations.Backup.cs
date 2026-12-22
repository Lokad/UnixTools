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
            var slash = path.LastIndexOf('/');
            var parent = PathResolution.ResolveReadArgument(slash == 0 ? "/" : path[..slash], ShellPath.Root);
            var listing = await host.ListDirectoryAsync(parent.Lookup, DirectoryMetadataRequest.None,
                DirectorySnapshotRequest.None, DirectoryAccessPattern.SingleDirectory, token).ConfigureAwait(false);
            if (listing.Error is { } error)
            {
                await ReportPathErrorAsync(parent, error, token).ConfigureAwait(false);
                return null;
            }
            var prefix = destination.Absolute.FileName + ".~";
            foreach (var entry in listing.Entries)
            {
                token.ThrowIfCancellationRequested();
                if (entry.IsDot)
                    continue;
                if (!entry.HasValidName)
                {
                    await ReportPathErrorAsync(parent, DirectoryEntry.InvalidName, token).ConfigureAwait(false);
                    return null;
                }
                var name = entry.Name;
                if (name.Length <= prefix.Length + 1 || !name.EndsWith('~') ||
                    !name.StartsWith(prefix, StringComparison.Ordinal))
                    continue;
                var digits = name.AsSpan(prefix.Length, name.Length - prefix.Length - 1);
                if (digits[0] == '0' || digits.ContainsAnyExceptInRange('0', '9'))
                    continue;
                if (version == null || digits.Length > version.Length ||
                    digits.Length == version.Length && digits.SequenceCompareTo(version) > 0)
                    version = digits.ToString();
            }
            if (version == null && backup.Mode == BackupMode.Numbered)
                version = "0";
        }

        // A losing exclusive rename can retry the next number. Bound retries in a busy directory.
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            if (version != null)
                version = Increment(version);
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
                    SameIdentity(existing, previous) || _written?.ContainsKey(sibling.Absolute) == true)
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

        static string Increment(string digits)
        {
            var index = digits.Length - 1;
            while (index >= 0 && digits[index] == '9')
                index--;
            return index < 0 ? "1" + new string('0', digits.Length)
                : digits[..index] + (char)(digits[index] + 1) + new string('0', digits.Length - index - 1);
        }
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
