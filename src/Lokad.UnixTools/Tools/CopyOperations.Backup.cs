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
    private async Task<ResolvedPath?> BackupAsync(BackupNames backup, ResolvedPath source, FilePathInfo incoming,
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

        var path = destination.Lookup.Path.TrimEnd('/');
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            var result = await backup.FindSeriesAsync(host, destination, attempt > 0, token).ConfigureAwait(false);
            if (result.Error is { } error)
            {
                await ReportPathErrorAsync(result.Parent, error, token).ConfigureAwait(false);
                return null;
            }
            var version = result.Series?.Next;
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
                if (ContainsSource(sibling.Absolute, token))
                    return await RejectAsync(sibling, "backup would overwrite a source\n").ConfigureAwait(false);
            }

            var mode = version == null ? FileOverwriteMode.ReplaceExisting : FileOverwriteMode.RequireNewDestination;
            var failure = await host.RenameEntryAsync(destination.Lookup.EntryPath, sibling.Lookup.EntryPath, mode, token)
                .ConfigureAwait(false);
            if (failure == null)
            {
                if (result.Series is { } series && version != null)
                    series.Largest = version;
                return sibling;
            }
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

    private string[]? _sourcePaths;

    private bool ContainsSource(ShellPath sibling, CancellationToken token)
    {
        if (operands.Sources.Count == 1)
            return sibling.IsEqualToOrParentOf(operands.Sources[0].Absolute);

        if (_sourcePaths == null)
        {
            // Borrow the invocation's strings and admit only the sorted reference array.
            var bytes = 64L + IntPtr.Size * (long)operands.Sources.Count;
            _memory.Grow(bytes);
            _trackedBytes += bytes;
            var paths = new string[operands.Sources.Count];
            for (var index = 0; index < paths.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                paths[index] = operands.Sources[index].Absolute.Path;
            }
            Array.Sort(paths, StringComparer.Ordinal);
            _sourcePaths = paths;
        }

        if (Array.BinarySearch(_sourcePaths, sibling.Path, StringComparer.Ordinal) >= 0)
            return true;
        var prefix = sibling.Path + "/";
        var lower = Array.BinarySearch(_sourcePaths, prefix, StringComparer.Ordinal);
        return lower >= 0 || ~lower < _sourcePaths.Length && _sourcePaths[~lower].StartsWith(prefix, StringComparison.Ordinal);
    }

    // Undo the first rename only while the original slot remains free. A partial
    // write or a competing creator must leave the backup available for recovery.
    private async Task RestoreAsync(ResolvedPath backup, ResolvedPath destination)
    {
        _backups?.Invalidate();
        var failure = await host.RenameEntryAsync(backup.Lookup.EntryPath, destination.Lookup.EntryPath,
            FileOverwriteMode.RequireNewDestination, CancellationToken.None).ConfigureAwait(false);
        if (failure is { } error)
            await diagnostics.WriteAsync(ShellToolErrors.FormatTransferError(_commandName, backup.Display,
                destination.Display, error with { Operand = FileTransferOperand.Operation }), CancellationToken.None).ConfigureAwait(false);
    }
}
