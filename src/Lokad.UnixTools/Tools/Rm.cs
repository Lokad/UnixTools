using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Cli;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

[Arguments("Removes files and directories.", AllowSingleDashLongOptions = false)]
public partial record RmArgs
{
    [Argument("Recursive deletion.", ShortNames = new[] { 'r', 'R' }, Long = "recursive", AllowRepeated = true)] public bool Recursive { get; init; }
    [Argument("Force (ignore missing).", Short = 'f', Long = "force", AllowRepeated = true)] public bool Force { get; init; }
    [Argument("Remove empty directories.", Short = 'd', Long = "dir", AllowRepeated = true)]
    public bool Directory { get; init; }
    [Argument("Report each successful removal.", Short = 'v', Long = "verbose", AllowRepeated = true)]
    public bool Verbose { get; init; }
    [Argument("Display help.", Long = "help", IsHelp = true, AllowRepeated = true)] public bool Help { get; init; }
    [Argument("Paths to remove.", Name = "path")] public RawShellPath[] Paths { get; init; } = [];
}

/// <summary>Removes files and directories through host operations.</summary>
/// <remarks>
/// Supports recursive deletes with <c>-r</c>/<c>-R</c> and force with <c>-f</c>.
/// </remarks>
public sealed class Rm : IShellTool
{
    private readonly IReadOnlyList<ResolvedPath> _paths;
    private readonly FileDescriptor _stdErr;
    private readonly FileDescriptor _stdOut;
    private readonly RmArgs _args;

    private Rm(
        IReadOnlyList<ResolvedPath> paths,
        CommandInvocation invocation,
        RmArgs args)
    {
        _paths = paths;
        _stdErr = invocation.StdErr;
        _stdOut = invocation.StdOut;
        _args = args;
    }

    /// <summary>Parses rm invocations; returns null for other commands.</summary>
    /// <remarks>Parser errors exit 2; missing operands exit 1 unless force is set.</remarks>
    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (invocation.CommandName != "rm" && !invocation.CommandName.EndsWith("/rm"))
        {
            return null;
        }

        RmArgs args;
        try
        {
            if (!invocation.TryGetTextArguments(out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            var tokens = TextToolIO.TokenizeArguments<RmArgs>(textArguments);
            if (Parser.IsHelpRequested<RmArgs>(tokens))
                return TextToolHelp.FromArguments<RmArgs>("rm", invocation.StdOut, failureExitCode: 1);
            args = Parser.ParseTokenized<RmArgs>(tokens);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"rm: {ex.Message}\n"), invocation, 1);
        }

        if (args.Paths.Length == 0 && !args.Force)
        {
            return new Error(Utf8Text.Encode("rm: missing operand\n"), invocation, 1);
        }

        var currentDirectory = invocation.CurrentDirectory;
        var paths = args.Paths
            .Select(p => PathResolution.ResolveReadArgument(p.Raw, currentDirectory))
            .ToList();

        return new Rm(paths, invocation, args);
    }

    /// <summary>
    /// Executes the rm tool using the provided host.
    /// </summary>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        var verbose = new VerboseOutput(host, "rm", _stdOut, diagnostics, _args.Verbose);
        var hadError = false;
        for (var index = 0; index < _paths.Count && verbose.CanContinue; index++)
        {
            var path = _paths[index];
            var result = await RemovePathAsync(path).ConfigureAwait(false);
            hadError |= !result;
        }

        return hadError || verbose.Failed ? 1 : 0;

        async Task<bool> RemovePathAsync(ResolvedPath path)
        {
            var lookup = new FilePathLookup(path.Lookup.EntryPath, FileLinkFollowing.NoFollow);
            if (_args.Recursive || _args.Directory)
            {
                var infos = await host.ResolvePathsAsync([lookup], FilePathInfoRequest.KindOnly, FileSnapshotRequest.None, cancellationToken)
                    .ConfigureAwait(false);
                if (infos[0].Error is { } lookupError)
                    return await ReportFailureAsync(path, lookupError, directOperand: true).ConfigureAwait(false);
                if (infos[0].Info.Kind == FilePathKind.Directory)
                {
                    // Normalization discards terminal dots; inspect the operand as written.
                    var refusal = path.Absolute.IsRoot ? "refusing to remove root directory\n"
                        : path.Lookup.HasFinalDotComponent ? "refusing to remove '.' or '..' directory\n"
                        : null;
                    if (refusal is not null)
                    {
                        await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("rm", path.Display, new OperationError(refusal)), cancellationToken)
                            .ConfigureAwait(false);
                        return false;
                    }
                    if (!_args.Recursive)
                    {
                        var failure = await host.DeleteDirectoryAsync(lookup.EntryPath, cancellationToken).ConfigureAwait(false);
                        return await ReportDeletionAsync(path, failure, directory: true, directOperand: false).ConfigureAwait(false);
                    }
                    // Recursive removal switches to canonical paths after validating the operand.
                    if (await PathResolution.CheckMutationParentAsync(host, lookup, path.Absolute, cancellationToken)
                            .ConfigureAwait(false) is { } parentError)
                        return await ReportFailureAsync(path, parentError, directOperand: true).ConfigureAwait(false);
                    return await RemoveDirectoryRecursiveAsync(path).ConfigureAwait(false);
                }
            }

            var deleteError = await host.DeleteFileAsync(lookup.EntryPath, cancellationToken)
                .ConfigureAwait(false);
            return await ReportDeletionAsync(path, deleteError, directory: false, directOperand: true).ConfigureAwait(false);
        }

        async Task<bool> RemoveDirectoryRecursiveAsync(ResolvedPath path)
        {
            // A trailing slash must not turn a final link into a recursive deletion of its target.
            var lookup = new FilePathLookup(RawShellPath.Parse(path.Lookup.Path.TrimEnd('/')),
                ShellPath.Root, FileLinkFollowing.NoFollow);
            var listing = await host.ListDirectoryAsync(lookup, cancellationToken).ConfigureAwait(false);
            if (listing.Error is { } error)
            {
                // A previously confirmed directory turning into a file is a failed
                // traversal. Never authorize deleting its parent in this case.
                if (!listing.HasListing)
                    return await ReportFailureAsync(path, error, directOperand: false).ConfigureAwait(false);
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("rm", path.Display, error), cancellationToken)
                    .ConfigureAwait(false);
                return false;
            }
            // Removal may delete directories traversed by the original operand.
            path = new ResolvedPath(path.Display, path.Absolute);
            var entries = listing.Entries;
            var childrenRemoved = true;
            for (var index = 0; index < entries.Count && verbose.CanContinue; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = entries[index];
                if (entry.IsDot)
                    continue;
                if (!path.TryChild(entry.Name, out var childPath))
                {
                    await ReportFailureAsync(path, DirectoryEntry.InvalidName, directOperand: false).ConfigureAwait(false);
                    childrenRemoved = false;
                    continue;
                }
                if (entry.IsDirectory)
                {
                    childrenRemoved &= await RemoveDirectoryRecursiveAsync(childPath)
                        .ConfigureAwait(false);
                }
                else
                {
                    var deleteError = await host.DeleteFileAsync(new FileEntryPath(childPath.Absolute), cancellationToken).ConfigureAwait(false);
                    childrenRemoved &= await ReportDeletionAsync(childPath, deleteError, directory: false, directOperand: false).ConfigureAwait(false);
                }
            }

            // Failed children explain why the parent must remain; do not report it again.
            if (!childrenRemoved || !verbose.CanContinue)
                return childrenRemoved;

            var removeError = await host.DeleteDirectoryAsync(new FileEntryPath(path.Absolute),
                cancellationToken).ConfigureAwait(false);
            return await ReportDeletionAsync(path, removeError, directory: true, directOperand: false).ConfigureAwait(false);
        }

        async Task<bool> ReportDeletionAsync(ResolvedPath path, OperationError? result, bool directory, bool directOperand)
        {
            if (result is { } failure)
                return await ReportFailureAsync(path, failure, directOperand).ConfigureAwait(false);
            if (_args.Verbose)
            {
                var action = directory ? "removed directory" : "removed";
                await verbose.WriteLineAsync($"{action} {UnixPathFormatting.Quote(path.Display)}", cancellationToken)
                    .ConfigureAwait(false);
            }
            return true;
        }

        async Task<bool> ReportFailureAsync(ResolvedPath failedPath, OperationError failure, bool directOperand)
        {
            if (_args.Force && (failure.Kind == OperationErrorKind.NotFound
                || directOperand && failure.Kind == OperationErrorKind.NotDirectory))
                return true;
            await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("rm", failedPath.Display, failure), cancellationToken)
                .ConfigureAwait(false);
            return false;
        }
    }
}
