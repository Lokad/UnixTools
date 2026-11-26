using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;

namespace Lokad.UnixTools.Tools;

public sealed class Sed : IShellTool
{
    private readonly SedInvocation _invocation;

    private readonly IUnixRegexEngine? _regexEngine;
    private readonly UnixRegexTextMode _regexTextMode;

    private Sed(SedInvocation invocation, IUnixRegexEngine? regexEngine, UnixRegexTextMode regexTextMode)
    {
        _invocation = invocation;
        _regexEngine = regexEngine;
        _regexTextMode = regexTextMode;
    }

    /// <summary>Parses an invocation for scripts that do not require a regex engine.</summary>
    public static IShellTool? TryParse(CommandInvocation invocation) => TryParse(invocation, null);

    /// <summary>Parses an invocation and uses the supplied engine in UTF-8 mode.</summary>
    public static IShellTool? TryParse(CommandInvocation invocation, IUnixRegexEngine? regexEngine) =>
        TryParse(invocation, regexEngine, UnixRegexTextMode.Utf8);

    internal static IShellTool? TryParse(
        CommandInvocation invocation, IUnixRegexEngine? regexEngine, UnixRegexTextMode regexTextMode)
    {
        if (invocation == null)
        {
            throw new ArgumentNullException(nameof(invocation));
        }

        if (!IsSedName(invocation.CommandName))
        {
            return null;
        }

        return new Sed(SedCommandLineParser.Parse(invocation), regexEngine, regexTextMode);
    }

    public Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        if (host == null)
        {
            throw new ArgumentNullException(nameof(host));
        }

        return SedExecutor.ExecuteAsync(host, _invocation, _regexEngine, _regexTextMode, cancellationToken);
    }

    private static bool IsSedName(string name) => name is "sed" || name.EndsWith("/sed");
}
