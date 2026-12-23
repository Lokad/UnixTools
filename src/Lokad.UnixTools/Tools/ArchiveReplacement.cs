using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

/// <summary>Finish an extracted member (including integrity checks and close)
/// before moving an occupied destination or publishing the new file.</summary>
internal static class ArchiveReplacement
{
    internal static async Task<OperationError?> WriteAsync(IShellHost host, ShellDiagnosticWriter diagnostics,
        string command, ResolvedPath? archive, ResolvedPath target, FileMetadata? original, BackupOptions? backup,
        Func<Stream, Task> write, CancellationToken token)
    {
        if (target.Absolute.Equals(archive?.Absolute))
            return new OperationError("Refusing to overwrite the input archive\n");
        bool Reserved(ShellPath candidate) =>
            backup is { Mode: BackupMode.Simple or BackupMode.Existing } options &&
            candidate.FileName.AsSpan(target.Absolute.FileName.Length).SequenceEqual(options.Suffix);

        var temporary = await TemporaryOutput.CreateAsync(host, target, "." + command + "-tmp", Reserved, token)
            .ConfigureAwait(false);
        if (temporary.Opened.FileDescriptor is not { } descriptor)
            return temporary.Opened.Error ?? new OperationError("Cannot create temporary output\n");

        ResolvedPath? saved = null;
        ResolvedPath? previous = null;
        ResolvedPath? displaced = null;
        FileIdentity? displacedIdentity = null;
        var published = false;
        try
        {
            if (await host.WriteAndCloseAsync(descriptor, write, token).ConfigureAwait(false) is { } close)
                return close;
            token.ThrowIfCancellationRequested();
            var mode = FileOverwriteMode.RequireNewDestination;
            if (original is { } expected)
            {
                if (backup is { } options)
                {
                    if (await SaveAsync(options, expected).ConfigureAwait(false) is { } error)
                        return error;
                }
                else
                {
                    if (await TemporaryOutput.ValidateReplacementAsync(host, target.Lookup, expected, token)
                            .ConfigureAwait(false) is { } error)
                        return error;
                    mode = FileOverwriteMode.ReplaceExisting;
                }
            }

            if (await temporary.VerifyAsync(host, token).ConfigureAwait(false) is { } stageError)
                return stageError;
            var rename = await host.RenameEntryAsync(temporary.Path.Lookup.EntryPath, target.Lookup.EntryPath, mode, token)
                .ConfigureAwait(false);
            if (rename is { } failed)
                return failed.Error;
            published = true;
            if (displaced is { } stale)
                return await FileChange.VerifyIdentityAsync(host, stale.Lookup, displacedIdentity, CancellationToken.None)
                    .ConfigureAwait(false) ?? await host.DeleteFileAsync(stale.Lookup.EntryPath, CancellationToken.None)
                    .ConfigureAwait(false);
            return null;
        }
        finally
        {
            if (!published)
            {
                // Do not replace a competing arrival during rollback. If a
                // restore fails the retained sibling is the recovery copy.
                if (saved is { } copy)
                    await RestoreAsync(copy, target, original?.Identity).ConfigureAwait(false);
                if (previous is { } old && displaced is { } undo)
                    await RestoreAsync(undo, old, displacedIdentity).ConfigureAwait(false);
                await temporary.DiscardAsync(host, diagnostics, command, token).ConfigureAwait(false);
            }
        }

        async Task<OperationError?> SaveAsync(BackupOptions options, FileMetadata expected)
        {
            string? version = null;
            if (options.Mode is BackupMode.Numbered or BackupMode.Existing)
            {
                var next = await BackupNames.FindVersionAsync(host, target, options.Mode, token).ConfigureAwait(false);
                if (next.Error != null)
                    return next.Error;
                version = next.Version;
            }

            FileIdentity? input = null;
            if (archive is { } path)
            {
                var source = await LookupAsync(path).ConfigureAwait(false);
                if (source.Error != null)
                    return source.Error;
                if (source.Info.HasMetadata)
                    input = source.Info.Metadata.Identity;
                if (input != null && input == expected.Identity)
                    return new OperationError("Refusing to overwrite the input archive\n");
            }

            // Info-ZIP uses the first free suffix. GNU numbered backups
            // continue the largest decimal version in the directory.
            for (var index = 0; index <= 99999; index++)
            {
                token.ThrowIfCancellationRequested();
                if (version != null)
                    version = BackupNames.Increment(version);
                var suffix = version != null ? ".~" + version + "~" :
                    index == 0 ? options.Suffix : options.Suffix + index;
                if (!TrySibling(target, suffix, out var sibling))
                    return new OperationError(PathResolution.PathLimitMessage + "\n");
                var occupied = await LookupAsync(sibling).ConfigureAwait(false);
                if (occupied.Error != null)
                    return occupied.Error;
                if (occupied.Info.Kind != FilePathKind.Missing)
                {
                    if (options.Mode == BackupMode.FirstFree || version != null)
                        continue;
                    if (sibling.Absolute.Equals(temporary.Path.Absolute) || sibling.Absolute.Equals(archive?.Absolute) ||
                        occupied.Info.Kind != FilePathKind.File || !occupied.Info.HasMetadata ||
                        occupied.Info.Metadata.Identity is { } id && (id == input || id == expected.Identity))
                        return new OperationError("Unsafe backup destination\n");

                    // Keep the previous simple backup recoverable until both
                    // renames have succeeded. Never claim an occupied undo path.
                    ResolvedPath undo;
                    for (var attempt = 0; ; attempt++)
                    {
                        token.ThrowIfCancellationRequested();
                        if (!TrySibling(sibling, attempt == 0 ? ".undo" : $".undo.{attempt}", out undo))
                            return new OperationError(PathResolution.PathLimitMessage + "\n");
                        var displacedBackup = await host.RenameEntryAsync(sibling.Lookup.EntryPath, undo.Lookup.EntryPath,
                            FileOverwriteMode.RequireNewDestination, token).ConfigureAwait(false);
                        if (displacedBackup == null)
                            break;
                        if (attempt >= 31 || displacedBackup is not
                            { Operand: FileTransferOperand.Destination, Error.Kind: OperationErrorKind.AlreadyExists })
                            return displacedBackup.Value.Error;
                    }
                    previous = sibling;
                    displaced = undo;
                    displacedIdentity = occupied.Info.Metadata.Identity;
                }
                if (await TemporaryOutput.ValidateReplacementAsync(host, target.Lookup, expected, token)
                        .ConfigureAwait(false) is { } changed)
                    return changed;
                var move = await host.RenameEntryAsync(target.Lookup.EntryPath, sibling.Lookup.EntryPath,
                    FileOverwriteMode.RequireNewDestination, token).ConfigureAwait(false);
                if (move == null)
                {
                    saved = sibling;
                    return null;
                }
                if ((options.Mode != BackupMode.FirstFree && version == null) ||
                    move is not { Operand: FileTransferOperand.Destination, Error.Kind: OperationErrorKind.AlreadyExists })
                    return move.Value.Error;
            }
            return new OperationError("No available backup name\n");
        }

        async Task<FilePathResolutionResult> LookupAsync(ResolvedPath path) =>
            (await host.ResolvePathsAsync([path.Lookup], FilePathInfoRequest.Metadata,
                FileSnapshotRequest.None, token).ConfigureAwait(false))[0];

        async Task RestoreAsync(ResolvedPath source, ResolvedPath destination, FileIdentity? identity)
        {
            try
            {
                if (await FileChange.VerifyIdentityAsync(host, source.Lookup, identity, CancellationToken.None)
                        .ConfigureAwait(false) is { } changed)
                {
                    await diagnostics.WriteAsync(ShellToolErrors.FormatPathError(command, source.Display, changed),
                        CancellationToken.None).ConfigureAwait(false);
                    return;
                }
                if (await host.RenameEntryAsync(source.Lookup.EntryPath, destination.Lookup.EntryPath,
                        FileOverwriteMode.RequireNewDestination, CancellationToken.None).ConfigureAwait(false) is { } failure)
                    await diagnostics.WriteAsync(ShellToolErrors.FormatTransferError(command, source.Display,
                        destination.Display, failure), CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Still attempt remaining cleanup without replacing the original failure.
            }
        }

        static bool TrySibling(ResolvedPath original, string suffix, out ResolvedPath path)
        {
            path = default;
            if (suffix.Length > PathResolution.MaximumPathCharacters - original.Lookup.Path.Length ||
                !PathResolution.TryResolveArgument(original.Lookup.Path + suffix, ShellPath.Root, out var resolved))
                return false;
            path = resolved.WithLinkFollowing(FileLinkFollowing.NoFollow);
            return true;
        }
    }
}
