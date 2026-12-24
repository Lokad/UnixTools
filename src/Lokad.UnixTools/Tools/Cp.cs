using System;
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

[Arguments("Copies files.", ShortOptionSyntax = ShortOptionSyntax.AttachedValues, AllowSingleDashLongOptions = false)]
public partial record CpArgs
{
    [Argument("Follow symbolic links throughout the copy.", Short = 'L', Long = "dereference", AllowRepeated = true)]
    public bool Dereference { get; init; }
    [Argument("Follow only command-line source links.", Short = 'H', AllowRepeated = true)]
    public bool FollowOperands { get; init; }
    [Argument("Inspect links directly. Link creation is unavailable.", Short = 'P', Long = "no-dereference", AllowRepeated = true)]
    public bool Physical { get; init; }
    [Argument("Recursive copy.", ShortNames = new[] { 'r', 'R' }, Long = "recursive", AllowRepeated = true)] public bool Recursive { get; init; }
    [Argument("Do not overwrite existing files.", Short = 'n', Long = "no-clobber", AllowRepeated = true)] public bool NoClobber { get; init; }
    [Argument("Preserve source paths inside an existing destination directory.", Long = "parents", AllowRepeated = true)] public bool Parents { get; init; }
    [Argument("Prompt on stderr before replacement, reading one reply from stdin.", Short = 'i', Long = "interactive", AllowRepeated = true)]
    public bool Interactive { get; init; }
    [Argument("Allow overwrite without cancelling -i or -n.", Short = 'f', Long = "force", AllowRepeated = true)]
    public bool Force { get; init; }
    [Argument("Replace only older files.", Short = 'u', AllowRepeated = true)]
    public bool Update { get; init; }
    [Argument("Control replacement (all, older, none, none-fail or a unique prefix).", Long = "update")]
    public IReadOnlyList<OptionalValue<string>> Updates { get; init; } = [];
    [Argument("Back up existing destinations.", Short = 'b', AllowRepeated = true)]
    public bool Backup { get; init; }
    [Argument("Back up existing destinations (none, simple, existing, numbered or a unique prefix).", Long = "backup")]
    public IReadOnlyList<OptionalValue<string>> Backups { get; init; } = [];
    [Argument("Use this simple backup suffix.", Short = 'S', Long = "suffix", ConsumeNextValueVerbatim = true)]
    public string[] Suffixes { get; init; } = [];
    [Argument("Remove trailing slashes on source operands.", Long = "strip-trailing-slashes", AllowRepeated = true)]
    public bool StripTrailingSlashes { get; init; }
    [Argument("Report each successful transfer.", Short = 'v', Long = "verbose", AllowRepeated = true)]
    public bool Verbose { get; init; }
    [Argument("Place all sources in this directory.", Short = 't', Long = "target-directory", ConsumeNextValueVerbatim = true)]
    public RawShellPath[] TargetDirectories { get; init; } = [];
    [Argument("Treat the destination as the exact target.", Short = 'T', Long = "no-target-directory", AllowRepeated = true)]
    public bool NoTargetDirectory { get; init; }
    [Argument("Display help.", Long = "help", IsHelp = true, AllowRepeated = true)] public bool Help { get; init; }
    [Argument("Source and destination paths.", Name = "path")] public RawShellPath[] Paths { get; init; } = [];
}

/// <summary> A minimal implementation of the cp tool. </summary>
public sealed class Cp : IShellTool
{
    private static readonly string[] LongNames = TextToolIO.GnuOptionNames<CpArgs>(
        "archive", "attributes-only", "context", "copy-contents", "debug", "keep-directory-symlink",
        "link", "no-preserve", "one-file-system", "preserve", "reflink", "remove-destination", "sparse", "symbolic-link");

    /// <summary> Error prefix for directory omission when recursion is disabled. </summary>
    private static readonly ReadOnlyMemory<byte> ErrorOmitDirectory = Utf8Text.Encode("cp: omitting directory ");
    private readonly TransferOperands _operands;
    private readonly TransferPolicy _policy;
    /// <summary>Working directory used to resolve source traversal requirements.</summary>
    private readonly ShellPath _currentDirectory;
    private readonly FileDescriptor _stdIn;
    private readonly FileDescriptor _stdErr;
    private readonly FileDescriptor _stdOut;
    private readonly bool _verbose;
    private readonly bool _stripTrailingSlashes;
    private readonly bool _recursive;
    private readonly bool _parents;
    private readonly IReadOnlyList<RawShellPath> _paths;

    private Cp(
        TransferOperands operands,
        TransferPolicy policy,
        CommandInvocation invocation,
        CpArgs args)
    {
        _operands = operands;
        _policy = policy;
        _currentDirectory = invocation.CurrentDirectory;
        _stdIn = invocation.StdIn;
        _stdErr = invocation.StdErr;
        _stdOut = invocation.StdOut;
        _verbose = args.Verbose;
        _stripTrailingSlashes = args.StripTrailingSlashes;
        _recursive = args.Recursive;
        _parents = args.Parents;
        _paths = args.Paths;
    }

    /// <summary>
    ///     If the provided command invocation is a 'cp' call, parse and return it,
    ///     otherwise return null.
    /// </summary>
    /// <remarks>
    ///     If the invocation is a 'cp' call but the arguments are invalid or the
    ///     parsing fails, returns a tool that emits its errors on stderr and exits with a nonzero status.
    /// </remarks>
    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (!IsCpName(invocation.CommandName))
        {
            return null;
        }

        CpArgs args;
        TransferPolicy policy;
        try
        {
            if (!TextToolIO.TryGetGnuArguments(invocation, LongNames, [('S', "suffix"), ('t', "target-directory")],
                    out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            var tokens = TextToolIO.TokenizeArguments<CpArgs>(textArguments);
            if (Parser.IsHelpRequested<CpArgs>(tokens))
                return TextToolHelp.FromArguments<CpArgs>("cp", invocation.StdOut, failureExitCode: 1);
            if (!TransferOptions.TryRead(invocation, tokens, TransferKind.Copy, out policy, out var parsed, out var optionError))
                return new Error(Utf8Text.Encode($"cp: {optionError}\n"), invocation, 1);
            args = Parser.ParseTokenized<CpArgs>(parsed);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"cp: {ex.Message}\n"), invocation, 1);
        }

        if (!TransferOperands.TryResolve(args.Paths, args.TargetDirectories, args.NoTargetDirectory, args.Parents,
                invocation.CurrentDirectory, out var operands, out var error))
            return new Error(Utf8Text.Encode($"cp: {error}\n"), invocation, 1);
        return new Cp(operands, policy, invocation, args);
    }

    /// <summary>
    /// Executes the cp tool using the provided host.
    /// </summary>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        var verbose = new VerboseOutput(host, "cp", _stdOut, diagnostics, _verbose);
        var hadError = false;
        using var transfers = new CopyOperations(host, diagnostics, verbose, TransferKind.Copy, _policy, _operands, _stdIn);
        var mode = await transfers.ResolveTargetAsync(cancellationToken).ConfigureAwait(false);
        if (mode == null)
            return 1;
        var destinationIsDirectory = mode == TargetMode.Directory;

        for (var index = 0; index < _operands.Sources.Count && transfers.CanContinue; index++)
        {
            var source = _policy.Links == CopyLinks.Physical || _recursive && _policy.Links == CopyLinks.Default
                ? _operands.Sources[index].WithLinkFollowing(FileLinkFollowing.NoFollow)
                : _operands.Sources[index];
            // GNU cp applies this normalization when building a child of a target directory.
            var argument = _paths[index];
            if (_stripTrailingSlashes && destinationIsDirectory)
            {
                source = TransferOperands.StripTrailingSlashes(source);
                if (argument.Raw.EndsWith('/') && argument.Raw.AsSpan().TrimEnd('/').Length != 0)
                    argument = RawShellPath.Parse(argument.Raw.TrimEnd('/'));
            }
            try
            {
                var result = await CopyPathAsync(source, argument)
                    .ConfigureAwait(false);
                hadError |= !result;
            }
            catch (ShellPathInfoException error)
            {
                // The shared --parents traversal/creation helpers expose lookup failures as exceptions.
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("cp", Utf8Text.Encode(error.Path.Path),
                    error.Error), cancellationToken).ConfigureAwait(false);
                hadError = true;
            }
        }

        return hadError || verbose.Failed ? 1 : 0;

        async Task<bool> CopyPathAsync(ResolvedPath source, RawShellPath sourceArgument)
        {
            var destination = _operands.Target;
            if (_parents)
            {
                var sourcePrefix = sourceArgument.Raw.StartsWith('/') ? "" : _currentDirectory.Path;
                if (!PathResolution.FitsPathLimits(destination.Lookup.Path, sourceArgument.Raw)
                    || !PathResolution.FitsPathLimits(sourcePrefix, sourceArgument.Raw))
                {
                    await diagnostics.WriteAsync($"cp: {PathResolution.PathLimitMessage}\n", cancellationToken)
                        .ConfigureAwait(false);
                    return false;
                }
            }
            // Validate the source's full traversal before --parents can create destination directories.
            if (await transfers.TryGetSourceInfoAsync(source, cancellationToken).ConfigureAwait(false) is not { } info)
                return false;
            var kind = info.Kind;
            if (kind == FilePathKind.SymbolicLink)
            {
                await transfers.ReportPathErrorAsync(source, CopyOperations.UnsupportedLink, cancellationToken)
                    .ConfigureAwait(false);
                return false;
            }

            var target = destination;
            FilePathLookup? parentDirectory = null;
            if (_parents)
            {
                // Use the operand as written: the resolved source would add the working
                // directory to relative paths. A leading slash must not replace the destination.
                var relative = sourceArgument.Raw.TrimStart('/');
                if (relative.Length == 0)
                    relative = ".";
                if (!await transfers.CheckMutationDirectoryAsync(destination, cancellationToken).ConfigureAwait(false))
                    return false;

                if (!PathResolution.TryResolveArgument(relative, destination, out var preserved))
                {
                    await diagnostics.WriteAsync(
                            $"cp: cannot resolve destination for '{sourceArgument.Raw}': '..' goes above the root\n",
                            cancellationToken)
                        .ConfigureAwait(false);
                    return false;
                }
                var prefix = destination.Display.Span.TrimEnd((byte)'/');
                target = preserved.WithDisplay(Utf8Text.AppendPath(prefix.IsEmpty ? "/"u8 : prefix, relative));
                var slash = target.Lookup.Path.LastIndexOf('/');
                parentDirectory = new FilePathLookup(RawShellPath.Parse(slash == 0 ? "/" : target.Lookup.Path[..slash]),
                    ShellPath.Root, FileLinkFollowing.Follow);
            }
            else if (destinationIsDirectory && !source.Absolute.IsRoot && !source.Lookup.HasFinalDotComponent)
            {
                target = destination.Child(source.Absolute.FileName);
            }

            if (kind == FilePathKind.Directory)
            {
                if (!_recursive)
                {
                    await diagnostics.WriteAsync(FormatOmitDirectory(source.Display), cancellationToken)
                        .ConfigureAwait(false);
                    return false;
                }

                if (source.Absolute.IsEqualToOrParentOf(target.Absolute))
                {
                    await diagnostics.WriteAsync(
                            $"cp: cannot copy '{Utf8Text.Decode(source.Display)}' to itself or a subdirectory, '{target.Absolute.Path}'\n",
                            cancellationToken)
                        .ConfigureAwait(false);
                    return false;
                }
                if (!await transfers.CheckMutationDirectoryAsync(source, cancellationToken).ConfigureAwait(false))
                    return false;
                if (destinationIsDirectory && !_parents
                    && !await transfers.CheckMutationDirectoryAsync(destination, cancellationToken).ConfigureAwait(false))
                    return false;
            }

            if (_parents && !await CheckParentTraversalsAsync(target).ConfigureAwait(false))
                return false;

            if (parentDirectory is { } directory)
            {
                foreach (var step in directory.CreationSteps())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var result = await host.CreateDirectoryAsync(step, cancellationToken).ConfigureAwait(false);
                    if (result is DirectoryCreationResult.Failed failure)
                    {
                        var slash = target.Display.Span.LastIndexOf((byte)'/');
                        var parentDisplay = target.Display[..(slash == 0 ? 1 : slash)];
                        await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("cp", parentDisplay, failure.Error),
                            cancellationToken).ConfigureAwait(false);
                        return false;
                    }
                    if (_verbose && result is DirectoryCreationResult.Created)
                    {
                        // GNU --parents reports each new prefix without quoting.
                        var remaining = target.Lookup.Path.Length - step.Path.Length;
                        if (remaining >= sourceArgument.Raw.Length)
                            continue;
                        var sourceDisplay = sourceArgument.Raw[..^remaining];
                        var destinationDisplay = Utf8Text.Decode(target.Display)[..^remaining];
                        await verbose.WriteLineAsync($"{sourceDisplay} -> {destinationDisplay}", cancellationToken)
                            .ConfigureAwait(false);
                        if (!verbose.CanContinue)
                            return true;
                    }
                }
            }

            if (kind == FilePathKind.Directory)
                return await transfers.CopyDirectoryAsync(source, target, DirectoryAncestor.Root(info), cancellationToken).ConfigureAwait(false);

            return await transfers.TransferOperandAsync(source, info, target, cancellationToken).ConfigureAwait(false);

            async Task<bool> CheckParentTraversalsAsync(ResolvedPath path)
            {
                // The existing destination is checked. Check each appended '..' crossing
                // a link before creating any parents; missing directories can be created.
                var lookup = path.Lookup.Path;
                var start = destination.Lookup.Path.TrimEnd('/').Length;
                for (var index = lookup.IndexOf("/..", start, StringComparison.Ordinal); index >= 0;
                     index = lookup.IndexOf("/..", index + 3, StringComparison.Ordinal))
                {
                    var end = index + 3;
                    if (end < lookup.Length && lookup[end] != '/')
                        continue;
                    var before = RawShellPath.Parse(index == 0 ? "/" : lookup[..index])
                        .ToAbsoluteClamped(ShellPath.Root, null);
                    var infos = await host.ResolvePathsAsync(
                        [new FilePathLookup(before, FileLinkFollowing.NoFollow)], FilePathInfoRequest.KindOnly, FileSnapshotRequest.None, cancellationToken)
                        .ConfigureAwait(false);
                    if (infos[0].Error is { } error)
                    {
                        await transfers.ReportPathErrorAsync(path, error, cancellationToken).ConfigureAwait(false);
                        return false;
                    }
                    if (infos[0].Info.Kind != FilePathKind.SymbolicLink)
                        continue;
                    // Earlier crossings are already checked. Use their normalized prefix
                    // so a missing directory discarded by '..' does not prevent this lookup.
                    var after = PathResolution.ResolveReadArgument(before.Path + "/..", ShellPath.Root);
                    if (!await transfers.CheckMutationDirectoryAsync(after, cancellationToken).ConfigureAwait(false))
                        return false;
                }
                return true;
            }
        }
    }

    /// <summary>
    /// Formats the error for omitting a directory without recursion.
    /// </summary>
    private static ReadOnlyMemory<byte> FormatOmitDirectory(ReadOnlyMemory<byte> path)
    {
        var buffer = new byte[ErrorOmitDirectory.Length + path.Length + 1];
        ErrorOmitDirectory.CopyTo(buffer.AsMemory());
        path.CopyTo(buffer.AsMemory(ErrorOmitDirectory.Length));
        buffer[^1] = (byte)'\n';
        return buffer;
    }

    /// <summary>
    /// Returns true when the invocation name refers to cp.
    /// </summary>
    private static bool IsCpName(string name) => name is "cp" || name.EndsWith("/cp");
}
