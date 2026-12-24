using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Cli;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

[Arguments("Moves files.", ShortOptionSyntax = ShortOptionSyntax.AttachedValues, AllowSingleDashLongOptions = false)]
public partial record MvArgs
{
    [Argument("Use host rename only (the default).", Long = "no-copy", AllowRepeated = true)]
    public bool NoCopy { get; init; }
    [Argument("No-clobber: do not overwrite.", Short = 'n', Long = "no-clobber", AllowRepeated = true)] public bool NoClobber { get; init; }
    [Argument("Prompt on stderr before replacement, reading one reply from stdin.", Short = 'i', Long = "interactive", AllowRepeated = true)]
    public bool Interactive { get; init; }
    [Argument("Allow host overwrite without prompting.", Short = 'f', Long = "force", AllowRepeated = true)]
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

/// <summary> A minimal implementation of the mv tool. </summary>
public sealed class Mv : IShellTool
{
    private static readonly string[] LongNames = TextToolIO.GnuOptionNames<MvArgs>(
        "context", "debug", "exchange");

    private readonly TransferOperands _operands;
    private readonly TransferPolicy _policy;
    private readonly FileDescriptor _stdIn;
    private readonly FileDescriptor _stdErr;
    private readonly FileDescriptor _stdOut;
    private readonly bool _verbose;
    private readonly bool _stripTrailingSlashes;

    private Mv(
        TransferOperands operands,
        TransferPolicy policy,
        CommandInvocation invocation,
        MvArgs args)
    {
        _operands = operands;
        _policy = policy;
        _stdIn = invocation.StdIn;
        _stdErr = invocation.StdErr;
        _stdOut = invocation.StdOut;
        _verbose = args.Verbose;
        _stripTrailingSlashes = args.StripTrailingSlashes;
    }

    /// <summary>
    ///     If the provided command invocation is a 'mv' call, parse and return it,
    ///     otherwise return null.
    /// </summary>
    /// <remarks>
    ///     If the invocation is a 'mv' call but the arguments are invalid or the
    ///     parsing fails, returns a tool that emits its errors on stderr and exits with a nonzero status.
    /// </remarks>
    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (!IsMvName(invocation.CommandName))
        {
            return null;
        }

        MvArgs args;
        TransferPolicy policy;
        try
        {
            if (!TextToolIO.TryGetGnuArguments(invocation, LongNames, [('S', "suffix"), ('t', "target-directory")],
                    out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            var tokens = TextToolIO.TokenizeArguments<MvArgs>(textArguments);
            if (Parser.IsHelpRequested<MvArgs>(tokens))
                return TextToolHelp.FromArguments<MvArgs>("mv", invocation.StdOut, failureExitCode: 1);
            if (!TransferOptions.TryRead(invocation, tokens, TransferKind.Move, out policy, out var parsed, out var optionError))
                return new Error(Utf8Text.Encode($"mv: {optionError}\n"), invocation, 1);
            args = Parser.ParseTokenized<MvArgs>(parsed);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"mv: {ex.Message}\n"), invocation, 1);
        }

        if (!TransferOperands.TryResolve(args.Paths, args.TargetDirectories, args.NoTargetDirectory, false,
                invocation.CurrentDirectory, out var operands, out var error))
            return new Error(Utf8Text.Encode($"mv: {error}\n"), invocation, 1);
        return new Mv(operands, policy, invocation, args);
    }

    /// <summary>
    /// Executes the mv tool using the provided host.
    /// </summary>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        var verbose = new VerboseOutput(host, "mv", _stdOut, diagnostics, _verbose);
        var hadError = false;
        using var transfers = new CopyOperations(host, diagnostics, verbose, TransferKind.Move, _policy, _operands, _stdIn);
        // GNU -n can skip an occupied regular file before enforcing a trailing
        // slash. Never use the shortened spelling for an actual rename.
        if (_policy.Update == TransferUpdate.None && _operands.Mode != TargetMode.Directory &&
            _operands.Target.Lookup.Path.EndsWith('/') &&
            await SkipOccupiedAsync(_operands.Sources[0], _operands.Target).ConfigureAwait(false))
            return 0;
        var mode = await transfers.ResolveTargetAsync(cancellationToken).ConfigureAwait(false);
        if (mode == null)
            return 1;
        var destinationIsDirectory = mode == TargetMode.Directory;

        foreach (var operand in _operands.Sources)
        {
            if (!transfers.CanContinue)
                break;
            var source = operand.WithLinkFollowing(FileLinkFollowing.NoFollow);
            if (_stripTrailingSlashes && !transfers.InferredMissingTarget)
                source = TransferOperands.StripTrailingSlashes(source);
            var target = destinationIsDirectory && !source.Absolute.IsRoot
                ? _operands.Target.Child(source.Absolute.FileName, FileLinkFollowing.NoFollow)
                : _operands.Target.WithLinkFollowing(FileLinkFollowing.NoFollow);
            if (_policy.Update == TransferUpdate.None && source.Lookup.Path.EndsWith('/') &&
                await SkipOccupiedAsync(source, target).ConfigureAwait(false))
                continue;
            // Even -n must report an inaccessible or missing source.
            if (await transfers.TryGetSourceInfoAsync(source, cancellationToken).ConfigureAwait(false) is not { } info
                || !await transfers.TransferOperandAsync(source, info, target, cancellationToken).ConfigureAwait(false))
                hadError = true;
        }

        return hadError || verbose.Failed ? 1 : 0;

        async Task<bool> SkipOccupiedAsync(ResolvedPath source, ResolvedPath target)
        {
            var destination = TransferOperands.StripTrailingSlashes(target).WithLinkFollowing(FileLinkFollowing.NoFollow);
            var incoming = TransferOperands.StripTrailingSlashes(source).WithLinkFollowing(FileLinkFollowing.NoFollow);
            var results = await host.ResolvePathsAsync([destination.Lookup, incoming.Lookup],
                FilePathInfoRequest.KindOnly, FileSnapshotRequest.None, cancellationToken).ConfigureAwait(false);
            return results[0] is { Error: null, Info.Kind: FilePathKind.File } &&
                results[1] is { Error: null, Info.Kind: FilePathKind.File };
        }
    }

    /// <summary>
    /// Returns true when the invocation name refers to mv.
    /// </summary>
    private static bool IsMvName(string name) => name is "mv" || name.EndsWith("/mv");
}
