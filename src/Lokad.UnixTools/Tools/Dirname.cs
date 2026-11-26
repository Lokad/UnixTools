using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

/// <summary>Prints each path with its final component removed.</summary>
public sealed class Dirname : IShellTool
{
    private const string CommandName = "dirname";

    private readonly IReadOnlyList<ShellValue> _paths;
    private readonly FileDescriptor _stdOut;

    private Dirname(IReadOnlyList<ShellValue> paths, FileDescriptor stdOut)
    {
        _paths = paths;
        _stdOut = stdOut;
    }

    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (!string.Equals(invocation.CommandName, CommandName, StringComparison.Ordinal))
            return null;

        if (invocation.Arguments.Count == 0)
            return new Error(Utf8Text.Encode("dirname: missing operand\n"), invocation, 1);
        if (!invocation.TryChargeArgumentCopies(out var error))
            return new Error(error, invocation, 2);

        return new Dirname(invocation.Arguments, invocation.StdOut);
    }

    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        using var output = new ByteMemoryBuilder(0, host.MemoryBudget);
        foreach (var path in _paths)
            output.Append(ShellPathText.GetDirectoryName(path).Bytes).Append((byte)'\n');

        return (await host.WriteAsync(_stdOut, output.ToMemory(), cancellationToken)
            .ConfigureAwait(false)).IsError ? 1 : 0;
    }
}
