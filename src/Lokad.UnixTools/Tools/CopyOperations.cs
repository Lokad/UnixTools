using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

internal enum TransferKind { Copy, Move }

/// <summary>One invocation's source checks, successful targets and host transfer policy.</summary>
internal sealed class CopyOperations(
    IShellHost host, ShellDiagnosticWriter diagnostics, TransferKind operation, bool noClobber, int sourceCount)
    : IDisposable
{
    private readonly string _commandName = operation == TransferKind.Copy ? "cp" : "mv";
    private readonly Dictionary<ShellPath, string>? _written = sourceCount > 1 ? new() : null;
    private readonly MemoryCapacity _memory = new(host.MemoryBudget, 0);
    private long _writtenBytes;

    public void Dispose() => _memory.Dispose();

    public async Task<FilePathKind?> TryGetSourceKindAsync(ResolvedPath source, CancellationToken cancellationToken)
    {
        var kind = await TryGetPathKindAsync(source, cancellationToken).ConfigureAwait(false);
        if (kind != FilePathKind.Missing)
            return kind;

        await diagnostics.WriteAsync(ShellToolErrors.FormatPathError(_commandName, source.Display, null),
            cancellationToken).ConfigureAwait(false);
        return null;
    }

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
        diagnostics.WriteAsync(ShellToolErrors.FormatPathError(_commandName, path.Display, error), cancellationToken);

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

    /// <summary>Protect explicit targets across operands. Recursive directory copies can merge.</summary>
    public Task<bool> TransferOperandAsync(ResolvedPath source, ResolvedPath destination, CancellationToken cancellationToken) =>
        TransferAsync(source, destination, _written, cancellationToken);

    private async Task<bool> TransferAsync(ResolvedPath source, ResolvedPath destination,
        Dictionary<ShellPath, string>? written, CancellationToken cancellationToken)
    {
        if (written != null && written.TryGetValue(destination.Absolute, out var previous))
        {
            if (operation == TransferKind.Copy && previous == SourceName(source))
            {
                await diagnostics.WriteAsync($"cp: warning: source file '{Utf8Text.Decode(source.Display)}' specified more than once\n",
                    cancellationToken).ConfigureAwait(false);
                return true;
            }
            if (noClobber)
                return true;
            await diagnostics.WriteAsync(
                $"{_commandName}: will not overwrite just-created '{Utf8Text.Decode(destination.Display)}' with '{Utf8Text.Decode(source.Display)}'\n",
                cancellationToken).ConfigureAwait(false);
            return false;
        }

        if (noClobber)
        {
            var kind = await TryGetPathKindAsync(destination, cancellationToken).ConfigureAwait(false);
            if (kind == null)
                return false;
            if (kind == FilePathKind.File || (operation == TransferKind.Move && kind != FilePathKind.Missing))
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

        // Account for the retained target, dictionary slots and resize overlap.
        // Source paths are already retained by the invocation.
        var nextBytes = _writtenBytes + 256L + 2L * destination.Absolute.Path.Length;
        if (written != null && !_memory.TryResize(nextBytes))
        {
            await diagnostics.WriteAsync($"{_commandName}: shared memory budget exhausted\n", cancellationToken)
                .ConfigureAwait(false);
            return false;
        }

        var mode = noClobber ? FileOverwriteMode.RequireNewDestination : FileOverwriteMode.ReplaceExisting;
        var error = operation == TransferKind.Move
            ? await host.RenameEntryAsync(source.Lookup.EntryPath, destination.Lookup.EntryPath, mode, cancellationToken)
                .ConfigureAwait(false)
            : await host.CopyFileAsync(source.Lookup, destination.Lookup, mode, cancellationToken).ConfigureAwait(false);
        if (noClobber && error is { Operand: FileTransferOperand.Destination, Error.Kind: OperationErrorKind.AlreadyExists })
            return true;
        if (error is { } failure)
        {
            await diagnostics.WriteAsync(
                ShellToolErrors.FormatTransferError(_commandName, source.Display, destination.Display, failure),
                cancellationToken).ConfigureAwait(false);
            return false;
        }
        if (written != null)
        {
            written.Add(destination.Absolute, SourceName(source));
            _writtenBytes = nextBytes;
        }
        return true;
    }

    // Dot segments can be removed, but a link followed by ".." can reach a
    // different source even when the two lexical absolute paths are equal.
    private static string SourceName(ResolvedPath source) =>
        source.Lookup.Path.Contains("/../", StringComparison.Ordinal) ? source.Lookup.Path : source.Absolute.Path;

    public async Task<bool> CopyDirectoryAsync(
        ResolvedPath source, ResolvedPath destination, CancellationToken cancellationToken)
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

        foreach (var entry in listing.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!entry.IsDot && !entry.HasValidName)
            {
                await ReportPathErrorAsync(source, DirectoryEntry.InvalidName, cancellationToken).ConfigureAwait(false);
                return false;
            }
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
            if (entry.IsDot)
                continue;
            var childSource = source.Child(entry.Name);
            var childDestination = destination.Child(entry.Name);
            var copied = entry.IsDirectory
                ? await CopyDirectoryAsync(childSource, childDestination, cancellationToken).ConfigureAwait(false)
                : await TransferAsync(childSource, childDestination, written: null, cancellationToken).ConfigureAwait(false);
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
