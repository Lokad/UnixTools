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

/// <summary>One invocation's source checks, successful targets and host transfer policy.</summary>
internal sealed partial class CopyOperations(
    IShellHost host, ShellDiagnosticWriter diagnostics, VerboseOutput verbose, TransferKind operation,
    TransferPolicy policy, TransferOperands operands, FileDescriptor input)
    : IDisposable
{
    private readonly string _commandName = operation == TransferKind.Copy ? "cp" : "mv";
    private readonly Confirmation? _prompt = policy.Interactive
        ? new Confirmation(host, input, diagnostics, operation == TransferKind.Copy ? "cp" : "mv") : null;
    internal bool CanContinue => verbose.CanContinue && _prompt?.Failed != true;
    private readonly HashSet<ShellPath>? _written =
        operands.Sources.Count > 1 && policy.Backup?.Mode != BackupMode.Numbered ? new() : null;
    private readonly MemoryCapacity _memory = new(host.MemoryBudget, 0);
    // A skipped copy counts for duplicate-source warnings, never for destination protection.
    private readonly HashSet<string>? _copySources =
        operands.Sources.Count > 1 && operation == TransferKind.Copy && policy.Backup == null ? new(StringComparer.Ordinal) : null;
    private long _trackedBytes;
    private FilePathInfo? _copyTarget;
    private FileIdentity? _targetDirectoryIdentity;
    internal bool InferredMissingTarget { get; private set; }
    private bool FollowChildren => policy.Links == CopyLinks.Logical;
    private FilePathInfoRequest InfoRequest => policy.Interactive || policy.Backup != null ||
        policy.Links is CopyLinks.Logical or CopyLinks.Roots || policy.Update == TransferUpdate.Older
        ? FilePathInfoRequest.Metadata : FilePathInfoRequest.KindOnly;

    internal static OperationError UnsupportedLink => new("cannot preserve symbolic links\n");

    private readonly BackupNames? _backups = policy.Backup is { } backup ? new(backup, host.MemoryBudget) : null;

    public void Dispose()
    {
        _backups?.Dispose();
        _memory.Dispose();
    }

    /// <summary>Resolves implicit targets and checks required directories before any transfer.</summary>
    public async Task<TargetMode?> ResolveTargetAsync(CancellationToken cancellationToken)
    {
        if (operands.Mode == TargetMode.Exact)
            return TargetMode.Exact;
        var info = await TryGetPathInfoAsync(operands.Target, cancellationToken).ConfigureAwait(false);
        if (info == null)
            return null;
        if (info.Value.Kind == FilePathKind.Directory)
        {
            if (info.Value.HasMetadata)
                _targetDirectoryIdentity = info.Value.Metadata.Identity;
            return TargetMode.Directory;
        }
        if (operands.Mode == TargetMode.Infer)
        {
            InferredMissingTarget = info.Value.Kind == FilePathKind.Missing;
            // A rename targets the link itself. Only cp reuses this followed lookup.
            if (operation == TransferKind.Copy)
                _copyTarget = info;
            return TargetMode.Exact;
        }
        await diagnostics.WriteAsync($"{_commandName}: target is not a directory\n", cancellationToken).ConfigureAwait(false);
        return null;
    }

    public async Task<FilePathInfo?> TryGetSourceInfoAsync(ResolvedPath source, CancellationToken cancellationToken)
    {
        var info = await TryGetPathInfoAsync(source, cancellationToken).ConfigureAwait(false);
        if (info?.Kind != FilePathKind.Missing)
            return info;

        await diagnostics.WriteAsync(ShellToolErrors.FormatPathError(_commandName, source.Display, null),
            cancellationToken).ConfigureAwait(false);
        return null;
    }

    /// <summary>Returns null after reporting a lookup failure; Missing is a successful lookup.</summary>
    private async Task<FilePathInfo?> TryGetPathInfoAsync(ResolvedPath path, CancellationToken cancellationToken)
    {
        var infos = await host.ResolvePathsAsync([path.Lookup], InfoRequest, FileSnapshotRequest.None, cancellationToken)
            .ConfigureAwait(false);
        if (infos[0].Error is { } error)
        {
            await ReportPathErrorAsync(path, error, cancellationToken).ConfigureAwait(false);
            return null;
        }
        return infos[0].Info;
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
    public Task<bool> TransferOperandAsync(ResolvedPath source, FilePathInfo info,
        ResolvedPath destination, CancellationToken cancellationToken) =>
        TransferAsync(source, info, destination, _written, cancellationToken);

    private async Task<bool> TransferAsync(ResolvedPath source, FilePathInfo sourceInfo, ResolvedPath destination,
        HashSet<ShellPath>? written, CancellationToken cancellationToken)
    {
        var conflict = written?.Contains(destination.Absolute) == true;
        var sources = written == null ? null : _copySources;
        if (sources?.Contains(SourceName(source)) == true)
        {
            await diagnostics.WriteAsync($"cp: warning: source file {UnixPathFormatting.Quote(source.Display)} specified more than once\n",
                cancellationToken).ConfigureAwait(false);
            return true;
        }

        var cached = _copyTarget.HasValue && operands.Target.Lookup == destination.Lookup ? _copyTarget : null;
        // A backup moves the directory entry, even when the last component is a link.
        if (policy.Backup != null)
        {
            destination = destination.WithLinkFollowing(FileLinkFollowing.NoFollow);
            cached = await TryGetPathInfoAsync(destination, cancellationToken).ConfigureAwait(false);
            if (cached == null)
                return false;
        }
        // Listings may omit metadata even when requested. Recheck a recursive
        // source only if the destination needs an age or identity comparison.
        var compareAge = policy.Update == TransferUpdate.Older && sourceInfo.Kind != FilePathKind.Directory &&
            (!conflict || operation == TransferKind.Copy);
        if ((compareAge || policy.Interactive) && cached == null)
        {
            cached = await TryGetPathInfoAsync(destination, cancellationToken).ConfigureAwait(false);
            if (cached == null)
                return false;
        }
        if (!sourceInfo.HasMetadata && cached is { Kind: not FilePathKind.Missing } &&
            (compareAge || policy.Interactive || policy.Backup != null))
        {
            if (await TryGetSourceInfoAsync(source, cancellationToken).ConfigureAwait(false) is not { } current)
                return false;
            sourceInfo = current;
        }

        var mode = FileOverwriteMode.ReplaceExisting;
        if (policy.Update is TransferUpdate.None or TransferUpdate.NoneFail)
        {
            if (conflict)
                return await SkipAsync().ConfigureAwait(false);
            var target = cached ?? await TryGetPathInfoAsync(destination, cancellationToken).ConfigureAwait(false);
            if (target == null)
                return false;
            if (target.Value.Kind != FilePathKind.Missing)
            {
                if (target.Value.Kind == FilePathKind.Directory && operation == TransferKind.Copy &&
                    operands.Mode != TargetMode.Exact)
                {
                    await ReportPathErrorAsync(destination,
                        new OperationError("Is a directory\n") { Kind = OperationErrorKind.IsDirectory }, cancellationToken)
                        .ConfigureAwait(false);
                    return false;
                }
                return await SkipAsync().ConfigureAwait(false);
            }
            mode = FileOverwriteMode.RequireNewDestination;
        }
        else if ((compareAge || policy.Interactive) && cached is { } targetInfo)
        {
            if (targetInfo.Kind == FilePathKind.Missing)
            {
                // Refuse to overwrite an arrival for which we never compared times.
                mode = FileOverwriteMode.RequireNewDestination;
            }
            else
            {
                var existing = targetInfo.Metadata;
                var incoming = sourceInfo.Metadata;
                if (source.Lookup.EntryPath == destination.Lookup.EntryPath ||
                    incoming.Identity != null && incoming.Identity == existing.Identity)
                {
                    await diagnostics.WriteAsync($"{_commandName}: {UnixPathFormatting.Quote(source.Display)} and " +
                        $"{UnixPathFormatting.Quote(destination.Display)} are the same file\n", cancellationToken).ConfigureAwait(false);
                    return false;
                }
                if (compareAge && incoming.ModifiedAt <= existing.ModifiedAt)
                    return await SkipAsync().ConfigureAwait(false);
            }
        }

        if (conflict)
        {
            await diagnostics.WriteAsync(
                $"{_commandName}: will not overwrite just-created {UnixPathFormatting.Quote(destination.Display)} " +
                $"with {UnixPathFormatting.Quote(source.Display)}\n", cancellationToken).ConfigureAwait(false);
            return false;
        }

        if (_prompt != null && cached is { Kind: not FilePathKind.Missing } previous)
        {
            if (!await _prompt.AskAsync($"overwrite {UnixPathFormatting.Quote(destination.Display)}", cancellationToken)
                    .ConfigureAwait(false) ||
                !await _prompt.StillCurrentAsync(destination, previous, cancellationToken).ConfigureAwait(false) ||
                !await _prompt.StillCurrentAsync(source, sourceInfo, cancellationToken).ConfigureAwait(false))
                return false;
        }

        // Account for the retained target, hash sets and resize overlap.
        // Source paths are already retained by the invocation.
        var addedBytes = (sources == null ? 256L : 384L) + 2L * destination.Absolute.Path.Length;
        if (written != null && !_memory.TryResize(_trackedBytes + addedBytes))
        {
            await diagnostics.WriteAsync($"{_commandName}: shared memory budget exhausted\n", cancellationToken)
                .ConfigureAwait(false);
            return false;
        }

        ResolvedPath? saved = null;
        if (_backups is { } backup && cached is { } existingTarget)
        {
            if (existingTarget.Kind != FilePathKind.Missing)
            {
                try
                {
                    saved = await BackupAsync(backup, source, sourceInfo, destination, existingTarget, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (MemoryBudgetExceededException)
                {
                    await diagnostics.WriteAsync($"{_commandName}: shared memory budget exhausted\n", cancellationToken)
                        .ConfigureAwait(false);
                    return false;
                }
                if (saved == null)
                    return false;
            }
            mode = FileOverwriteMode.RequireNewDestination;
        }

        FileTransferError? error;
        var completed = false;
        try
        {
            error = operation == TransferKind.Move
                ? await host.RenameEntryAsync(source.Lookup.EntryPath, destination.Lookup.EntryPath, mode, cancellationToken)
                    .ConfigureAwait(false)
                : await host.CopyFileAsync(source.Lookup, destination.Lookup, mode, cancellationToken).ConfigureAwait(false);
            completed = error == null;
        }
        finally
        {
            if (!completed && saved is { } original)
                await RestoreAsync(original, destination).ConfigureAwait(false);
        }
        if (policy.Update is TransferUpdate.None or TransferUpdate.NoneFail &&
            error is { Operand: FileTransferOperand.Destination, Error.Kind: OperationErrorKind.AlreadyExists })
            return await SkipAsync().ConfigureAwait(false);
        if (error is { } failure)
        {
            await diagnostics.WriteAsync(
                ShellToolErrors.FormatTransferError(_commandName, source.Display, destination.Display, failure),
                cancellationToken).ConfigureAwait(false);
            return false;
        }
        if (written != null)
        {
            written.Add(destination.Absolute);
            sources?.Add(SourceName(source));
            _trackedBytes += addedBytes;
        }
        if (verbose.Enabled)
            await ReportTransferAsync(source, destination, saved, cancellationToken).ConfigureAwait(false);
        return true;

        async ValueTask<bool> SkipAsync()
        {
            if (sources != null)
            {
                if (!_memory.TryResize(_trackedBytes + 128L))
                {
                    await diagnostics.WriteAsync("cp: shared memory budget exhausted\n", cancellationToken).ConfigureAwait(false);
                    return false;
                }
                sources.Add(SourceName(source));
                _trackedBytes += 128L;
            }
            if (policy.Update != TransferUpdate.NoneFail)
                return true;
            await diagnostics.WriteAsync($"{_commandName}: not replacing {UnixPathFormatting.Quote(destination.Display)}\n",
                cancellationToken).ConfigureAwait(false);
            return false;
        }
    }

    private ValueTask ReportTransferAsync(ResolvedPath source, ResolvedPath destination, ResolvedPath? backup, CancellationToken token)
    {
        var prefix = operation == TransferKind.Move ? "renamed " : "";
        var detail = backup is { } path ? $" (backup: {UnixPathFormatting.Quote(path.Display)})" : "";
        return verbose.WriteLineAsync(
            $"{prefix}{UnixPathFormatting.Quote(source.Display)} -> {UnixPathFormatting.Quote(destination.Display)}{detail}", token);
    }

    // Dot segments can be removed, but a link followed by ".." can reach a
    // different source even when the two lexical absolute paths are equal.
    private static string SourceName(ResolvedPath source) =>
        source.Lookup.Path.Contains("/../", StringComparison.Ordinal) ? source.Lookup.Path : source.Absolute.Path;

    public async Task<bool> CopyDirectoryAsync(
        ResolvedPath source, ResolvedPath destination, DirectoryAncestor ancestors, CancellationToken cancellationToken)
    {
        if (_targetDirectoryIdentity != null && ancestors.Contains(_targetDirectoryIdentity))
        {
            await ReportPathErrorAsync(source, new OperationError("cannot copy a directory into itself\n"), cancellationToken)
                .ConfigureAwait(false);
            return false;
        }
        // Recursive callers still use canonical paths to reject source subtrees.
        // Keep '..' resolution consistent with those checks before creating destinations.
        var valid = destination.Lookup.HasFinalDotComponent
            ? await CheckMutationDirectoryAsync(destination, cancellationToken).ConfigureAwait(false)
            : await CheckMutationPathAsync(destination, cancellationToken).ConfigureAwait(false);
        if (!valid)
            return false;
        // A partial enumeration cannot establish a recursive copy. Check it before
        // creating this destination or copying any child of the affected directory.
        var listing = await host.ListDirectoryAsync(source.Lookup,
            InfoRequest == FilePathInfoRequest.Metadata ? DirectoryMetadataRequest.Available : DirectoryMetadataRequest.None,
            DirectorySnapshotRequest.None, DirectoryAccessPattern.SingleDirectory, cancellationToken).ConfigureAwait(false);
        if (listing.Error is { } error)
        {
            await ReportPathErrorAsync(source, error, cancellationToken).ConfigureAwait(false);
            return false;
        }

        // Preserve the preflight guarantee for links and cycles. Keep each resolved
        // target paired with its listing index for use after destination creation.
        using var linkMemory = FollowChildren ? new MemoryCapacity(host.MemoryBudget, 0) : null;
        Dictionary<int, (FilePathInfo Info, DirectoryAncestor? Branch)>? followed = null;
        for (var index = 0; index < listing.Entries.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = listing.Entries[index];
            if (entry.IsDot)
                continue;
            if (!entry.HasValidName)
            {
                await ReportPathErrorAsync(source, DirectoryEntry.InvalidName, cancellationToken).ConfigureAwait(false);
                return false;
            }
            if (linkMemory != null && (entry.IsDirectory || entry.Kind == FilePathKind.SymbolicLink))
            {
                var child = source.Child(entry.Name);
                var result = await ancestors.ResolveChildAsync(host, child, entry, listing.Metadata?[index],
                    FileSnapshotRequest.None, cancellationToken).ConfigureAwait(false);
                if (result.Error != null || result.Info.Kind is FilePathKind.Missing or FilePathKind.SymbolicLink)
                {
                    await ReportPathErrorAsync(child, result.Error ?? (result.Info.Kind == FilePathKind.Missing
                        ? new OperationError("No such file or directory\n") : UnsupportedLink), cancellationToken).ConfigureAwait(false);
                    return false;
                }
                DirectoryAncestor? branch = null;
                if (result.Info.Kind == FilePathKind.Directory && (branch = ancestors.Descend(entry, result.Info)) == null)
                {
                    await ReportPathErrorAsync(child, new OperationError("cannot copy cyclic symbolic link\n"),
                        cancellationToken).ConfigureAwait(false);
                    return false;
                }
                linkMemory.Grow(512);
                (followed ??= []).Add(index, (result.Info, branch));
            }
            else if (entry.Kind == FilePathKind.SymbolicLink)
            {
                await ReportPathErrorAsync(source.Child(entry.Name, FileLinkFollowing.NoFollow), UnsupportedLink,
                    cancellationToken).ConfigureAwait(false);
                return false;
            }
        }

        var creation = await host.CreateDirectoryAsync(destination.Lookup, cancellationToken).ConfigureAwait(false);
        if (creation is DirectoryCreationResult.Failed failure)
        {
            await ReportPathErrorAsync(destination, failure.Error, cancellationToken).ConfigureAwait(false);
            return false;
        }

        if (verbose.Enabled && creation is DirectoryCreationResult.Created)
            await ReportTransferAsync(source, destination, null, cancellationToken).ConfigureAwait(false);
        var success = true;
        for (var index = 0; index < listing.Entries.Count && CanContinue; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = listing.Entries[index];
            if (entry.IsDot)
                continue;
            // The final component can change between listing and opening.
            var childSource = source.Child(entry.Name,
                FollowChildren && entry.Kind == FilePathKind.SymbolicLink ? FileLinkFollowing.Follow : FileLinkFollowing.NoFollow);
            var childDestination = destination.Child(entry.Name);
            var childInfo = listing.Metadata?[index] is { } metadata
                ? new FilePathInfo(entry.Kind, metadata) : FilePathInfo.FromKind(entry.Kind);
            var branch = ancestors;
            if (followed != null && followed.TryGetValue(index, out var resolved))
            {
                childInfo = resolved.Info;
                branch = resolved.Branch ?? ancestors;
            }
            var copied = childInfo.Kind == FilePathKind.Directory
                ? await CopyDirectoryAsync(childSource, childDestination, branch, cancellationToken).ConfigureAwait(false)
                : await TransferAsync(childSource, childInfo, childDestination, written: null, cancellationToken).ConfigureAwait(false);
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
