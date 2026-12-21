using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Commands;

namespace Lokad.UnixTools.Tools;

/// <summary>Prints each path with its final lexical component removed.</summary>
public sealed class Dirname : IShellTool
{
    private readonly PathComponents _components;

    internal Dirname(PathComponents components) => _components = components;

    public static IShellTool? TryParse(CommandInvocation invocation) =>
        invocation.CommandName == "dirname" ? PathComponents.Parse(invocation) : null;

    public Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken) =>
        _components.WriteAsync(host, ShellPathText.GetDirectoryName, cancellationToken);
}
