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

[Arguments("Removes empty directories.", AllowSingleDashLongOptions = false)]
public partial record RmdirArgs
{
    [Argument("Display help.", Long = "help", IsHelp = true, AllowRepeated = true)]
    public bool Help { get; init; }

    [Argument("Also remove empty parent directories.", Short = 'p', Long = "parents", AllowRepeated = true)]
    public bool Parents { get; init; }

    [Argument("Empty directories to remove.", Name = "dir")]
    public IReadOnlyList<RawShellPath> Dirs { get; init; } = [];
}

/// <summary>Removes empty directories through the host.</summary>
public sealed class Rmdir : IShellTool
{
    private readonly RmdirArgs _args;
    private readonly ShellPath _currentDirectory;
    private readonly FileDescriptor _stdErr;

    private Rmdir(RmdirArgs args, CommandInvocation invocation)
    {
        _args = args;
        _currentDirectory = invocation.CurrentDirectory;
        _stdErr = invocation.StdErr;
    }

    /// <summary>Parses rmdir invocations; returns null for other command names.</summary>
    /// <remarks>Missing operands produce status 1; unsupported options produce status 2.</remarks>
    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (invocation.CommandName != "rmdir" && !invocation.CommandName.EndsWith("/rmdir"))
            return null;

        try
        {
            if (!TextToolIO.TryTokenizeFlags<RmdirArgs>(invocation, "rmdir", out var classified, out var decodeError))
                return new Error(decodeError.Message, invocation, 2);
            var tokens = new TokenizedArguments(classified);
            if (Parser.IsHelpRequested<RmdirArgs>(tokens))
                return TextToolHelp.FromArguments<RmdirArgs>("rmdir", invocation.StdOut, failureExitCode: 1);
            var args = Parser.ParseTokenized<RmdirArgs>(tokens);
            return args.Dirs.Count == 0
                ? new Error(Utf8Text.Encode("rmdir: missing operand\n"), invocation, 1)
                : new Rmdir(args, invocation);
        }
        catch (ParseException ex)
        {
            return new Error(Utf8Text.Encode($"rmdir: {ex.Message}\n"), invocation, 2);
        }
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        var hadError = false;
        foreach (var operand in _args.Dirs)
        {
            // Ascend only components written by the caller. A relative name must
            // never implicitly remove the working directory or one of its parents.
            var path = operand;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var error = await host.DeleteDirectoryAsync(new FileEntryPath(path, _currentDirectory), cancellationToken)
                    .ConfigureAwait(false);
                if (error is { } failure)
                {
                    await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("rmdir", Utf8Text.Encode(path.Raw), failure),
                        cancellationToken).ConfigureAwait(false);
                    hadError = true;
                    break;
                }
                if (!_args.Parents)
                    break;
                var slash = path.Raw.AsSpan().TrimEnd('/').LastIndexOf('/');
                if (slash < 0)
                    break;
                var parent = path.Raw.AsSpan(0, slash).TrimEnd('/');
                if (parent.IsEmpty)
                    break;
                path = RawShellPath.Parse(parent.ToString());
            }
        }

        return hadError ? 1 : 0;
    }
}
