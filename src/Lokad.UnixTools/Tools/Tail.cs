using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;

namespace Lokad.UnixTools.Tools;

/// <summary>Emits a suffix or streams from an offset. Follow mode requires a live host and is unsupported.</summary>
public sealed class Tail : IShellTool
{
    private readonly IShellTool _command;

    private Tail(CommandInvocation invocation) => _command = TextSlice.Parse(invocation, TextSlice.Command.Tail);

    /// <summary>Recognizes tail and retains any parse diagnostic for execution.</summary>
    public static IShellTool? TryParse(CommandInvocation invocation) =>
        invocation.CommandName == "tail" || invocation.CommandName.EndsWith("/tail", StringComparison.Ordinal)
            ? new Tail(invocation) : null;

    /// <summary>Processes files in order, preserving borrowed stdin and any bytes returned with a read failure.</summary>
    public Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken) =>
        _command.ExecuteAsync(host, cancellationToken);
}
