using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Commands;

namespace Lokad.UnixTools.Tools;

/// <summary>Prints the final lexical component, optionally removing a suffix.</summary>
public sealed class Basename : IShellTool
{
    private readonly PathComponents _components;

    internal Basename(PathComponents components) => _components = components;

    public static IShellTool? TryParse(CommandInvocation invocation) =>
        invocation.CommandName == "basename" ? PathComponents.Parse(invocation) : null;

    public Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken) =>
        _components.WriteAsync(host, ShellPathText.GetBaseName, cancellationToken);
}
