using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tools;

/// <summary> An <see cref="IShellTool"/> that emits an error message on stderr and exits. </summary>
/// <param name="message">Error bytes; the caller must not mutate their storage afterward.</param>
/// <param name="invocation">Invocation whose stderr receives the error.</param>
/// <param name="errorCode">Exit status reported after writing.</param>
public sealed class Error(ReadOnlyMemory<byte> message, CommandInvocation invocation, int errorCode) : IShellTool
{
    private readonly ReadOnlyMemory<byte> _message = message;
    private readonly FileDescriptor _stdErr = invocation.StdErr;

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        await host.WriteAsync(_stdErr, _message, cancellationToken).ConfigureAwait(false);
        return errorCode;
    }
}
