using System;
using System.Linq;
using System.Collections.Generic;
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

/// <summary>Describes the command names requested from <c>which</c>.</summary>
[Arguments("Locates commands available through the shell host.")]
public partial record WhichArgs
{
    /// <summary>Gets the command names to resolve in operand order.</summary>
    [Argument("Command names to locate.", Name = "command")]
    public IReadOnlyList<string> CommandNames { get; init; } = [];
}

/// <summary>Resolves commands through the same host registry used for execution.</summary>
/// <remarks>
/// Reports host-supplied paths, not an operating-system PATH search. Unknown commands or an empty
/// operand list return 1; lookup and output failures return 1. Hosts return one result per operand.
/// </remarks>
public sealed class Which : IShellTool
{
    private const string CommandName = "which";

    private readonly IReadOnlyList<string> _commandNames;
    private readonly ShellPath _currentDirectory;
    private readonly IReadOnlyList<EnvironmentVariable> _environment;
    private readonly FileDescriptor _stdOut;
    private readonly FileDescriptor _stdErr;

    private Which(
        IReadOnlyList<string> commandNames,
        ShellPath currentDirectory,
        IReadOnlyList<EnvironmentVariable> environment,
        FileDescriptor stdOut,
        FileDescriptor stdErr)
    {
        _commandNames = commandNames;
        _currentDirectory = currentDirectory;
        _environment = environment;
        _stdOut = stdOut;
        _stdErr = stdErr;
    }

    /// <summary>Parses a <c>which</c> invocation or returns null for another command.</summary>
    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (!string.Equals(invocation.CommandName, CommandName, StringComparison.Ordinal))
            return null;

        WhichArgs args;
        try
        {
            if (!invocation.TryGetTextArguments(out var textArguments, out var decodeError))
                return new Error(decodeError, invocation, 2);
            var tokens = TextToolIO.TokenizeArguments<WhichArgs>(textArguments);
            args = Parser.ParseTokenized<WhichArgs>(tokens);
        }
        catch (ParseException error)
        {
            return new Error(Utf8Text.Encode($"which: {error.Message}\n"), invocation, 2);
        }

        return args.CommandNames.Count == 0
            ? new Error(Utf8Text.Encode("which: missing command name\n"), invocation, 1)
            : new Which(args.CommandNames, invocation.CurrentDirectory, invocation.Environment, invocation.StdOut, invocation.StdErr);
    }

    /// <summary>Writes resolved paths and lookup diagnostics, retaining failure across all operands.</summary>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        var resolutions = await host.ResolveCommandsAsync(_commandNames, _currentDirectory, _environment, cancellationToken)
            .ConfigureAwait(false);
        if (resolutions.Count != _commandNames.Count)
        {
            throw new InvalidOperationException(
                $"Host returned {resolutions.Count} command lookup results; "
                + $"expected {_commandNames.Count}.");
        }

        var failed = false;
        var outputStopped = false;
        var diagnostics = new ShellDiagnosticWriter(host, _stdErr);
        for (var index = 0; index < _commandNames.Count; index++)
        {
            if (resolutions[index] is CommandLookupResult.Failed failure)
            {
                failed = true;
                if (diagnostics.Result.CanAcceptMore)
                    await diagnostics.WriteAsync(
                        ShellToolErrors.FormatPathError(CommandName, Utf8Text.Encode(_commandNames[index]), failure.Error),
                        cancellationToken).ConfigureAwait(false);
                continue;
            }
            if (resolutions[index] is not CommandLookupResult.Found found)
            {
                failed = true;
                continue;
            }
            if (outputStopped || !diagnostics.CanWriteTo(_stdOut))
                continue;

            var output = await host.WriteAsync(
                    _stdOut,
                    Utf8Text.EncodeLine(found.ResolvedName),
                    cancellationToken)
                .ConfigureAwait(false);
            failed |= output.IsError;
            outputStopped = !output.CanAcceptMore;
            diagnostics.Observe(_stdOut, output);
        }

        return failed ? 1 : 0;
    }
}
