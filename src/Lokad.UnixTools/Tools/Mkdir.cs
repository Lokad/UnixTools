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

[Arguments("Creates directories.", ShortOptionSyntax = ShortOptionSyntax.AttachedValues,
    AllowSingleDashLongOptions = false)]
public partial record MkdirArgs
{
    [Argument("Display help.", Long = "help", IsHelp = true, AllowRepeated = true)]
    public bool Help { get; init; }

    [Argument("Create parent directories.", Short = 'p', Long = "parents", AllowRepeated = true)] public bool Parents { get; init; }
    [Argument("Validate mode syntax without changing permissions.", Short = 'm', Long = "mode",
        ConsumeNextValueVerbatim = true)] public string? Mode { get; init; }
    [Argument("Report each directory created.", Short = 'v', Long = "verbose", AllowRepeated = true)]
    public bool Verbose { get; init; }
    [Argument("Directories to create.", Name = "dir")] public RawShellPath[] Dirs { get; init; } = [];
}

/// <summary> A minimal implementation of the mkdir tool. </summary>
/// <remarks>
/// The host owns permissions. <c>-m</c> validates syntax only.
/// </remarks>
public sealed class Mkdir : IShellTool
{
    private static readonly string[] LongNames = TextToolIO.GnuOptionNames<MkdirArgs>(
        "context");

    /// <summary> Gets the requested directory paths parsed from the command line. </summary>
    private readonly IReadOnlyList<FilePathLookup> _paths;
    /// <summary> Gets the stderr descriptor used to report errors. </summary>
    private readonly FileDescriptor _stdErr;
    private readonly FileDescriptor _stdOut;
    /// <summary> Gets the parsed arguments. </summary>
    private readonly MkdirArgs _args;

    private Mkdir(
        IReadOnlyList<FilePathLookup> paths,
        CommandInvocation invocation,
        MkdirArgs args)
    {
        _paths = paths;
        _stdErr = invocation.StdErr;
        _stdOut = invocation.StdOut;
        _args = args;
    }

    /// <summary>
    ///     If the provided command invocation is a 'mkdir' call, parse and return it,
    ///     otherwise return null.
    /// </summary>
    /// <remarks>
    ///     If the invocation is a 'mkdir' call but the arguments are invalid or the
    ///     parsing fails, returns a tool that emits its errors on stderr and exits 2.
    /// </remarks>
    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (invocation == null)
        {
            throw new ArgumentNullException(nameof(invocation));
        }

        if (!IsMkdirName(invocation.CommandName))
        {
            return null;
        }

        MkdirArgs args;
        try
        {
            if (!TextToolIO.TryGetGnuArguments(invocation, LongNames, [('m', "mode")], out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            var tokens = TextToolIO.TokenizeArguments<MkdirArgs>(textArguments);
            if (Parser.IsHelpRequested<MkdirArgs>(tokens))
                return TextToolHelp.FromArguments<MkdirArgs>("mkdir", invocation.StdOut, failureExitCode: 1);
            args = Parser.ParseTokenized<MkdirArgs>(tokens);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"mkdir: {ex.Message}\n"), invocation, 1);
        }

        if (args.Mode is { } mode && !IsValidMode(mode))
            return new Error(Utf8Text.Encode($"mkdir: invalid mode '{mode}'\n"), invocation, 1);

        if (args.Dirs.Length == 0)
        {
            return new Error(Utf8Text.Encode("mkdir: missing operand\n"), invocation, 1);
        }

        var currentDirectory = invocation.CurrentDirectory;
        var paths = args.Dirs
            .Select(d => new FilePathLookup(d, currentDirectory, FileLinkFollowing.Follow))
            .ToList();

        return new Mkdir(paths, invocation, args);
    }

    private static bool IsValidMode(ReadOnlySpan<char> mode)
    {
        if (mode.IsEmpty)
            return false;
        if (char.IsAsciiDigit(mode[0]))
            return IsOctal(mode);

        foreach (var range in mode.Split(','))
        {
            var clause = mode[range];
            var index = 0;
            while (index < clause.Length && clause[index] is 'u' or 'g' or 'o' or 'a')
                index++;
            var explicitWho = index > 0;
            if (index == clause.Length)
                return false;
            while (index < clause.Length)
            {
                if (clause[index++] is not ('+' or '-' or '='))
                    return false;
                if (index < clause.Length && char.IsAsciiDigit(clause[index]))
                {
                    if (explicitWho || !IsOctal(clause[index..]))
                        return false;
                    break;
                }
                if (index < clause.Length && clause[index] is 'u' or 'g' or 'o')
                    index++;
                else
                    while (index < clause.Length && clause[index] is 'r' or 'w' or 'x' or 'X' or 's' or 't')
                        index++;
            }
        }
        return true;

        static bool IsOctal(ReadOnlySpan<char> digits)
        {
            var value = 0;
            foreach (var digit in digits)
            {
                if (digit is < '0' or > '7')
                    return false;
                value = value * 8 + digit - '0';
                if (value > 0xfff)
                    return false;
            }
            return true;
        }
    }

    /// <summary>
    /// Executes the mkdir tool using the provided host.
    /// </summary>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(host);
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        var verbose = new VerboseOutput(host, "mkdir", _stdOut, diagnostics, _args.Verbose);
        var hadError = false;
        for (var index = 0; index < _paths.Count && verbose.CanContinue; index++)
        {
            var path = _paths[index];
            var raw = _args.Dirs[index].Raw;
            var prefix = path.Path.Length - raw.Length;
            IEnumerable<FilePathLookup> steps = _args.Parents ? path.CreationSteps() : [path];
            foreach (var step in steps)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var result = await host.CreateDirectoryAsync(step, cancellationToken).ConfigureAwait(false);
                if (result is DirectoryCreationResult.Created)
                {
                    if (_args.Verbose && step.Path.Length > prefix)
                    {
                        var display = raw[..(step.Path.Length - prefix)];
                        await verbose.WriteLineAsync($"mkdir: created directory {UnixPathFormatting.Quote(display)}",
                            cancellationToken).ConfigureAwait(false);
                        if (!verbose.CanContinue)
                            break;
                    }
                    continue;
                }
                if (_args.Parents && result is DirectoryCreationResult.AlreadyExistsAsDirectory)
                    continue;

                var error = result is DirectoryCreationResult.Failed failure
                    ? failure.Error : new OperationError("File exists\n") { Kind = OperationErrorKind.AlreadyExists };
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("mkdir", Utf8Text.Encode(raw), error),
                    cancellationToken).ConfigureAwait(false);
                hadError = true;
                break;
            }
        }
        return hadError || verbose.Failed ? 1 : 0;
    }

    /// <summary>
    /// Returns true when the invocation name refers to mkdir.
    /// </summary>
    private static bool IsMkdirName(string name) => name is "mkdir" || name.EndsWith("/mkdir");
}
