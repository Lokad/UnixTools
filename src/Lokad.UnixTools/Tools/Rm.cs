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
    [Argument("Confirm every removal.", Short = 'i', AllowRepeated = true)]
    public bool Interactive { get; init; }
    [Argument("Prompt once for recursive removal or more than three paths.", Short = 'I', AllowRepeated = true)]
    public bool Once { get; init; }
    [Argument("Prompt always (default for this flag), once or never.", Long = "interactive")]
    public IReadOnlyList<OptionalValue<string>> Prompts { get; init; } = [];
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
    private static readonly string[] LongNames = TextToolIO.GnuOptionNames<RmArgs>(
        "no-preserve-root", "one-file-system", "preserve-root");

    private readonly IReadOnlyList<ResolvedPath?> _paths;
    private enum RemovalMode { Default, Force, Once, Always }
    private readonly record struct Policy(RemovalMode Mode, bool Recursive, bool Directory, bool Verbose);
    private readonly Policy _policy;
    private readonly FileDescriptor _stdIn;
    private readonly FileDescriptor _stdErr;
    private readonly FileDescriptor _stdOut;

    private Rm(
        IReadOnlyList<ResolvedPath?> paths,
        CommandInvocation invocation,
        Policy policy)
    {
        _paths = paths;
        _policy = policy;
        _stdIn = invocation.StdIn;
        _stdErr = invocation.StdErr;
        _stdOut = invocation.StdOut;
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
        IReadOnlyList<RawShellPath?> names;
        var mode = RemovalMode.Default;
        try
        {
            if (!TextToolIO.TryGetGnuArguments(invocation, LongNames, [], out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            var tokens = TextToolIO.TokenizeArguments<RmArgs>(textArguments);
            if (Parser.IsHelpRequested<RmArgs>(tokens))
                return TextToolHelp.FromArguments<RmArgs>("rm", invocation.StdOut, failureExitCode: 1);
            var parsed = new List<ITokenizedArguments>();
            Predicate<char> consume = flag =>
            {
                switch (flag)
                {
                    case 'f': mode = RemovalMode.Force; break;
                    case 'i': mode = RemovalMode.Always; break;
                    case 'I': mode = RemovalMode.Once; break;
                    default: return false;
                }
                return true;
            };
            while (tokens.Shift() is { } token)
            {
                switch (token)
                {
                    case ShortArgSet flags: TextToolIO.ReduceFlags(flags, parsed, consume); break;
                    case LongArg { Name: "force" }: mode = RemovalMode.Force; break;
                    case LongArg { Name: "interactive" }: mode = RemovalMode.Always; break;
                    case LongArgWithValue { Name: "interactive", Value: var valueText }:
                        if (valueText.Length == 0)
                            return Invalid(valueText);
                        if ("always".StartsWith(valueText, StringComparison.Ordinal) || "yes".StartsWith(valueText, StringComparison.Ordinal))
                            mode = RemovalMode.Always;
                        else if ("once".StartsWith(valueText, StringComparison.Ordinal))
                            mode = RemovalMode.Once;
                        else if ("never".StartsWith(valueText, StringComparison.Ordinal) || "none".StartsWith(valueText, StringComparison.Ordinal))
                            mode = mode == RemovalMode.Force ? mode : RemovalMode.Default;
                        else
                            return Invalid(valueText);
                        break;
                    case LongArgWithValue option:
                        return new Error(Utf8Text.Encode($"rm: option '--{option.Name}' does not accept a value\n"), invocation, 1);
                    default: parsed.Add(token); break;
                }
            }
            args = TextToolIO.ParsePathArguments<RmArgs>(parsed, args => args.Paths, out names);

            Error Invalid(string value) =>
                new(Utf8Text.Encode($"rm: invalid argument '{value}' for '--interactive'\n"), invocation, 1);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"rm: {ex.Message}\n"), invocation, 1);
        }

        if (names.Count == 0 && mode != RemovalMode.Force)
        {
            return new Error(Utf8Text.Encode("rm: missing operand\n"), invocation, 1);
        }

        var currentDirectory = invocation.CurrentDirectory;
        var paths = names
            .Select(p => p == null ? (ResolvedPath?)null : PathResolution.ResolveReadArgument(p.Raw, currentDirectory))
            .ToList();

        return new Rm(paths, invocation, new Policy(mode, args.Recursive, args.Directory, args.Verbose));
    }

    /// <summary>
    /// Executes the rm tool using the provided host.
    /// </summary>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        var verbose = new VerboseOutput(host, "rm", _stdOut, diagnostics, _policy.Verbose);
        var prompt = _policy.Mode is RemovalMode.Default or RemovalMode.Force ? null : new Confirmation(host, _stdIn, diagnostics, "rm");
        if (prompt != null && _policy.Mode == RemovalMode.Once && (_policy.Recursive || _paths.Count > 3))
        {
            var plural = _paths.Count == 1 ? "" : "s";
            var recursive = _policy.Recursive ? " recursively" : "";
            if (!await prompt.AskAsync($"remove {_paths.Count} argument{plural}{recursive}", cancellationToken).ConfigureAwait(false))
                return prompt.Failed ? 1 : 0;
        }
        var each = _policy.Mode == RemovalMode.Always;
        var hadError = false;
        for (var index = 0; index < _paths.Count && verbose.CanContinue && prompt?.Failed != true; index++)
        {
            if (_paths[index] is not { } path)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_policy.Mode != RemovalMode.Force)
                {
                    hadError = true;
                    await diagnostics.WriteAsync("rm: cannot remove '': No such file or directory\n", cancellationToken)
                        .ConfigureAwait(false);
                }
                continue;
            }
            var result = await RemovePathAsync(path).ConfigureAwait(false);
            hadError |= !result;
        }

        return hadError || verbose.Failed || prompt?.Failed == true ? 1 : 0;

        async Task<bool> RemovePathAsync(ResolvedPath path)
        {
            var lookup = new FilePathLookup(path.Lookup.EntryPath, FileLinkFollowing.NoFollow);
            if (each || _policy.Recursive || _policy.Directory)
            {
                var detail = each ? FilePathInfoRequest.Metadata : FilePathInfoRequest.KindOnly;
                var infos = await host.ResolvePathsAsync([lookup], detail, FileSnapshotRequest.None, cancellationToken)
                    .ConfigureAwait(false);
                if (infos[0].Error is { } lookupError)
                    return await ReportFailureAsync(path, lookupError, directOperand: true).ConfigureAwait(false);
                if (infos[0].Info.Kind == FilePathKind.Directory)
                {
                    if (!_policy.Recursive && !_policy.Directory)
                        return await RefuseDirectoryAsync(path).ConfigureAwait(false);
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
                    if (!_policy.Recursive)
                    {
                        if (each)
                        {
                            // A nonempty directory is not eligible for -d. Do not
                            // take the reply intended for the next eligible path.
                            var listing = await host.ListDirectoryAsync(lookup, cancellationToken).ConfigureAwait(false);
                            if (listing.Error is { } error)
                                return await ReportFailureAsync(path, error, directOperand: true).ConfigureAwait(false);
                            if (listing.Entries.Any(entry => !entry.IsDot))
                                return await RefuseDirectoryAsync(path).ConfigureAwait(false);
                            if (!await ConfirmAsync(path, infos[0].Info, false).ConfigureAwait(false))
                                return true;
                        }
                        var failure = await host.DeleteDirectoryAsync(lookup.EntryPath, cancellationToken).ConfigureAwait(false);
                        return await ReportDeletionAsync(path, failure, directory: true, directOperand: false).ConfigureAwait(false);
                    }
                    // Recursive removal switches to canonical paths after validating the operand.
                    if (await PathResolution.CheckMutationParentAsync(host, lookup, path.Absolute, cancellationToken)
                            .ConfigureAwait(false) is { } parentError)
                        return await ReportFailureAsync(path, parentError, directOperand: true).ConfigureAwait(false);
                    return await RemoveDirectoryRecursiveAsync(path).ConfigureAwait(false);
                }
                if (each && infos[0].Info.Kind == FilePathKind.Missing)
                    return await ReportFailureAsync(path, new OperationError("No such file or directory\n")
                        { Kind = OperationErrorKind.NotFound }, directOperand: true).ConfigureAwait(false);
                if (each && !await ConfirmAsync(path, infos[0].Info, false).ConfigureAwait(false))
                    return true;
            }

            var deleteError = await host.DeleteFileAsync(lookup.EntryPath, cancellationToken)
                .ConfigureAwait(false);
            return await ReportDeletionAsync(path, deleteError, directory: false, directOperand: true).ConfigureAwait(false);
        }

        async Task<bool> RefuseDirectoryAsync(ResolvedPath path)
        {
            await diagnostics.WriteAsync($"rm: cannot remove {UnixPathFormatting.Quote(path.Display)}: Is a directory\n",
                cancellationToken).ConfigureAwait(false);
            return false;
        }

        async ValueTask<bool> ConfirmAsync(ResolvedPath path, FilePathInfo info, bool descend)
        {
            if (prompt == null)
                return false;
            var kind = info.Kind switch
            {
                FilePathKind.Directory => "directory",
                FilePathKind.SymbolicLink => "symbolic link",
                FilePathKind.File when info.HasMetadata && info.Metadata.Size == 0 => "regular empty file",
                FilePathKind.File => "regular file",
                _ => "file"
            };
            var action = descend ? "descend into" : "remove";
            return await prompt.AskAsync($"{action} {kind} {UnixPathFormatting.Quote(path.Display)}", cancellationToken)
                    .ConfigureAwait(false)
                && await prompt.StillCurrentAsync(path.WithLinkFollowing(FileLinkFollowing.NoFollow), info, cancellationToken)
                    .ConfigureAwait(false);
        }

        async ValueTask<bool> ConfirmChildAsync(ResolvedPath path, bool directory, bool descend)
        {
            var lookup = path.WithLinkFollowing(FileLinkFollowing.NoFollow);
            var current = (await host.ResolvePathsAsync([lookup.Lookup], FilePathInfoRequest.Metadata,
                FileSnapshotRequest.None, cancellationToken).ConfigureAwait(false))[0];
            if (current.Error != null || current.Info.Kind == FilePathKind.Missing ||
                directory != (current.Info.Kind == FilePathKind.Directory))
            {
                hadError = true;
                await ReportFailureAsync(path, current.Error ?? new OperationError("Entry changed during removal\n"),
                    directOperand: false).ConfigureAwait(false);
                return false;
            }
            return await ConfirmAsync(path, current.Info, descend).ConfigureAwait(false);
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
            if (each && entries.Any(entry => !entry.IsDot)
                && !await ConfirmChildAsync(path, directory: true, descend: true).ConfigureAwait(false))
                return true;
            var childrenRemoved = true;
            for (var index = 0; index < entries.Count && verbose.CanContinue && prompt?.Failed != true; index++)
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
                    if (each && !await ConfirmChildAsync(childPath, directory: false, descend: false).ConfigureAwait(false))
                        continue;
                    var deleteError = await host.DeleteFileAsync(new FileEntryPath(childPath.Absolute), cancellationToken).ConfigureAwait(false);
                    childrenRemoved &= await ReportDeletionAsync(childPath, deleteError, directory: false, directOperand: false).ConfigureAwait(false);
                }
            }

            // Failed children explain why the parent must remain; do not report it again.
            if (!childrenRemoved || !verbose.CanContinue || prompt?.Failed == true)
                return childrenRemoved;
            if (each && !await ConfirmChildAsync(path, directory: true, descend: false).ConfigureAwait(false))
                return true;

            var removeError = await host.DeleteDirectoryAsync(new FileEntryPath(path.Absolute),
                cancellationToken).ConfigureAwait(false);
            return await ReportDeletionAsync(path, removeError, directory: true, directOperand: false).ConfigureAwait(false);
        }

        async Task<bool> ReportDeletionAsync(ResolvedPath path, OperationError? result, bool directory, bool directOperand)
        {
            if (result is { } failure)
                return await ReportFailureAsync(path, failure, directOperand).ConfigureAwait(false);
            if (_policy.Verbose)
            {
                var action = directory ? "removed directory" : "removed";
                await verbose.WriteLineAsync($"{action} {UnixPathFormatting.Quote(path.Display)}", cancellationToken)
                    .ConfigureAwait(false);
            }
            return true;
        }

        async Task<bool> ReportFailureAsync(ResolvedPath failedPath, OperationError failure, bool directOperand)
        {
            if (_policy.Mode == RemovalMode.Force && (failure.Kind == OperationErrorKind.NotFound
                || directOperand && failure.Kind == OperationErrorKind.NotDirectory))
                return true;
            await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("rm", failedPath.Display, failure), cancellationToken)
                .ConfigureAwait(false);
            return false;
        }
    }
}
