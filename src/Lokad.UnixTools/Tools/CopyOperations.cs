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

/// <summary>The destination may be inferred, explicitly a directory (-t), or the exact target (-T).</summary>
internal enum TargetMode { Infer, Directory, Exact }

internal readonly record struct TransferOperands(
    IReadOnlyList<ResolvedPath> Sources, ResolvedPath Target, TargetMode Mode)
{
    internal static bool TryResolve(
        IReadOnlyList<RawShellPath> paths, IReadOnlyList<RawShellPath> targets, bool exact, bool parents,
        ShellPath currentDirectory, out TransferOperands operands, out string error)
    {
        operands = default;
        if (targets.Count > 1)
            error = "multiple target directories specified";
        else if (targets.Count > 0 && exact)
            error = "cannot combine --target-directory and --no-target-directory";
        else if (paths.Count == 0)
            error = "missing file operand";
        else if (targets.Count == 0 && paths.Count == 1)
            error = $"missing destination file operand after {paths[0].Raw}";
        else if (exact && paths.Count > 2)
            error = $"extra operand '{paths[2].Raw}'";
        else if (parents && exact)
            error = "with --parents, the destination must be a directory";
        else
        {
            var sources = new ResolvedPath[targets.Count == 0 ? paths.Count - 1 : paths.Count];
            for (var index = 0; index < sources.Length; index++)
                sources[index] = PathResolution.ResolveReadArgument(paths[index].Raw, currentDirectory);
            var target = targets.Count == 0 ? paths[^1] : targets[0];
            var mode = exact ? TargetMode.Exact :
                targets.Count > 0 || sources.Length > 1 || parents ? TargetMode.Directory : TargetMode.Infer;
            operands = new TransferOperands(sources, PathResolution.ResolveReadArgument(target.Raw, currentDirectory), mode);
            error = string.Empty;
            return true;
        }
        return false;
    }
}

/// <summary>One invocation's source checks, successful targets and host transfer policy.</summary>
internal sealed class CopyOperations(
    IShellHost host, ShellDiagnosticWriter diagnostics, VerboseOutput verbose, TransferKind operation,
    bool noClobber, TransferOperands operands)
    : IDisposable
{
    private readonly string _commandName = operation == TransferKind.Copy ? "cp" : "mv";
    private readonly Dictionary<ShellPath, string>? _written = operands.Sources.Count > 1 ? new() : null;
    private readonly MemoryCapacity _memory = new(host.MemoryBudget, 0);
    private long _writtenBytes;

    internal static OperationError UnsupportedLink => new("cannot preserve symbolic links\n");

    public void Dispose() => _memory.Dispose();

    /// <summary>Resolves implicit targets and checks required directories before any transfer.</summary>
    public async Task<TargetMode?> ResolveTargetAsync(CancellationToken cancellationToken)
    {
        if (operands.Mode == TargetMode.Exact)
            return TargetMode.Exact;
        var kind = await TryGetPathKindAsync(operands.Target, cancellationToken).ConfigureAwait(false);
        if (kind == null)
            return null;
        if (kind == FilePathKind.Directory)
            return TargetMode.Directory;
        if (operands.Mode == TargetMode.Infer)
            return TargetMode.Exact;
        await diagnostics.WriteAsync($"{_commandName}: target is not a directory\n", cancellationToken).ConfigureAwait(false);
        return null;
    }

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
    private async Task<FilePathKind?> TryGetPathKindAsync(ResolvedPath path, CancellationToken cancellationToken)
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
            if (kind == FilePathKind.File || (operation == TransferKind.Move || operands.Mode == TargetMode.Exact)
                && kind != FilePathKind.Missing)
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
        if (verbose.Enabled)
            await ReportTransferAsync(source, destination, cancellationToken).ConfigureAwait(false);
        return true;
    }

    private ValueTask ReportTransferAsync(ResolvedPath source, ResolvedPath destination, CancellationToken token)
    {
        var prefix = operation == TransferKind.Move ? "renamed " : "";
        return verbose.WriteLineAsync(
            $"{prefix}{UnixPathFormatting.Quote(source.Display)} -> {UnixPathFormatting.Quote(destination.Display)}", token);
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
            if (entry.IsDot)
                continue;
            if (!entry.HasValidName)
            {
                await ReportPathErrorAsync(source, DirectoryEntry.InvalidName, cancellationToken).ConfigureAwait(false);
                return false;
            }
            if (entry.Kind == FilePathKind.SymbolicLink)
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
            await ReportTransferAsync(source, destination, cancellationToken).ConfigureAwait(false);
        var success = true;
        foreach (var entry in listing.Entries)
        {
            if (!verbose.CanContinue)
                break;
            if (entry.IsDot)
                continue;
            // The final component can change between listing and opening.
            var childSource = source.Child(entry.Name, FileLinkFollowing.NoFollow);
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
