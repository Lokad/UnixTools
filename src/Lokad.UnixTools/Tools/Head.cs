using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;

namespace Lokad.UnixTools.Tools;

/// <summary>Copies leading lines or bytes, or omits a suffix for negative counts.</summary>
public sealed class Head : IShellTool
{
    private readonly IShellTool _command;

    private Head(CommandInvocation invocation) => _command = TextSlice.Parse(invocation, TextSlice.Command.Head);

    /// <summary>Recognizes head and retains any parse diagnostic for execution.</summary>
    public static IShellTool? TryParse(CommandInvocation invocation) =>
        invocation.CommandName == "head" || invocation.CommandName.EndsWith("/head", StringComparison.Ordinal)
            ? new Head(invocation) : null;

    /// <summary>Processes files in order, preserving borrowed stdin and any bytes returned with a read failure.</summary>
    public Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken) =>
        _command.ExecuteAsync(host, cancellationToken);
}
