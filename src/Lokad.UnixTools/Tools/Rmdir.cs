using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Cli;
using System.Linq;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

[Arguments("Removes empty directories.", AllowSingleDashLongOptions = false)]
public partial record RmdirArgs
{
    [Argument("Display help.", Long = "help", IsHelp = true, AllowRepeated = true)]
    public bool Help { get; init; }

    [Argument("Empty directories to remove.", Name = "dir")]
    public IReadOnlyList<RawShellPath> Dirs { get; init; } = [];
}

/// <summary>Removes empty directories through the host.</summary>
public sealed class Rmdir : IShellTool
{
    private readonly IReadOnlyList<ResolvedPath> _paths;
    private readonly FileDescriptor _stdErr;

    private Rmdir(IReadOnlyList<ResolvedPath> paths, FileDescriptor stdErr)
    {
        _paths = paths;
        _stdErr = stdErr;
    }

    /// <summary>Parses rmdir invocations; returns null for other command names.</summary>
    /// <remarks>Missing operands produce status 1; unsupported options produce status 2.</remarks>
    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (invocation.CommandName != "rmdir" && !invocation.CommandName.EndsWith("/rmdir"))
            return null;

        try
        {
            if (!TextToolIO.TryTokenizeFlags<RmdirArgs>(invocation, "rmdir", ignoreLongOptionValues: false, out var classified, out var decodeError))
                return new Error(decodeError, invocation, 2);
            var tokens = new TokenizedArguments(classified);
            if (Parser.IsHelpRequested<RmdirArgs>(tokens))
                return TextToolHelp.FromArguments<RmdirArgs>("rmdir", invocation.StdOut, failureExitCode: 1);
            var args = Parser.ParseTokenized<RmdirArgs>(tokens);
            return args.Dirs.Count == 0
                ? new Error(Utf8Text.Encode("rmdir: missing operand\n"), invocation, 1)
                : new Rmdir(args.Dirs.Select(path => PathResolution.ResolveReadArgument(path.Raw, invocation.CurrentDirectory)).ToArray(),
                    invocation.StdErr);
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
        for (var index = 0; index < _paths.Count; index++)
        {
            var path = _paths[index];
            var deleteError = await host.DeleteDirectoryAsync(path.Lookup.EntryPath, cancellationToken)
                .ConfigureAwait(false);
            if (deleteError is { } failure)
            {
                await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("rmdir", path.Display, failure), cancellationToken)
                    .ConfigureAwait(false);
                hadError = true;
                continue;
            }
        }

        return hadError ? 1 : 0;
    }
}
