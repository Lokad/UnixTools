using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Formatting;

namespace Lokad.UnixTools.Tools;

/// <summary> A minimal implementation of the echo tool. </summary>
/// <remarks>
/// Shares byte formatting and option handling with the echo builtin.
/// </remarks>
public sealed class Echo : IShellTool
{
    private readonly CommandInvocation _invocation;

    private Echo(CommandInvocation invocation)
    {
        _invocation = invocation;
    }

    /// <summary>
    ///     If the provided command invocation is an 'echo' call, parse and return it,
    ///     otherwise return null.
    /// </summary>
    public static IShellTool? TryParse(CommandInvocation invocation) =>
        !string.Equals(invocation.CommandName, "echo", StringComparison.Ordinal)
            ? null
            : new Echo(invocation);

    /// <summary>
    /// Executes the echo tool using the provided host.
    /// </summary>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var format = EchoFormatting.GetOutputFormat(_invocation.Arguments);
        if (!_invocation.TryChargeArgumentCopies(format.Length, out var error))
        {
            return await new Error(error, _invocation, 2)
                .ExecuteAsync(host, cancellationToken).ConfigureAwait(false);
        }
        using var memory = host.MemoryBudget.CreateScope();
        var content = EchoFormatting.Format(_invocation.Arguments, format, memory);
        return (await host.WriteAsync(_invocation.StdOut, content, cancellationToken).ConfigureAwait(false)).IsError ? 1 : 0;
    }
}
