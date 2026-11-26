using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

/// <summary>Writes both output streams before throwing to exercise shell failure reporting.</summary>
internal sealed class FailingShellTool(
    CommandInvocation invocation,
    ReadOnlyMemory<byte> stdout,
    ReadOnlyMemory<byte> stderr,
    Exception failure) : IShellTool
{
    public Task BeforeFailure { get; init; } = Task.CompletedTask;

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        await host.WriteAsync(invocation.StdOut, stdout, cancellationToken).ConfigureAwait(false);
        await host.WriteAsync(invocation.StdErr, stderr, cancellationToken).ConfigureAwait(false);
        await BeforeFailure.ConfigureAwait(false);
        throw failure;
    }
}
