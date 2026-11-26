using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

/// <summary> A minimal implementation of the basename tool. </summary>
/// <remarks>
/// Returns lexical final path segments; two arguments mean path and removable suffix.
/// </remarks>
public sealed class Basename : IShellTool
{
    private const string CommandName = "basename";

    private readonly IReadOnlyList<ShellValue> _arguments;
    private readonly FileDescriptor _stdOut;

    private Basename(IReadOnlyList<ShellValue> arguments, FileDescriptor stdOut)
    {
        _arguments = arguments;
        _stdOut = stdOut;
    }

    /// <summary>
    ///     If the provided command invocation is a 'basename' call, parse and return it,
    ///     otherwise return null.
    /// </summary>
    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (!string.Equals(invocation.CommandName, CommandName, StringComparison.Ordinal))
            return null;

        if (invocation.Arguments.Count == 0)
            return new Error(Utf8Text.Encode("basename: missing operand\n"), invocation, 1);

        if (!invocation.TryChargeArgumentCopies(out var error))
            return new Error(error, invocation, 2);

        return new Basename(invocation.Arguments, invocation.StdOut);
    }

    /// <summary>
    /// Executes the basename tool using the provided host.
    /// </summary>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        using var builder = new ByteMemoryBuilder(0, host.MemoryBudget);
        if (_arguments.Count == 2)
        {
            var name = ShellPathText.GetBaseName(_arguments[0]);
            builder.Append(RemoveSuffix(name, _arguments[1]).Bytes).Append((byte)'\n');
        }
        else
        {
            foreach (var arg in _arguments)
                builder.Append(ShellPathText.GetBaseName(arg).Bytes).Append((byte)'\n');
        }

        return (await host.WriteAsync(_stdOut, builder.ToMemory(), cancellationToken)
            .ConfigureAwait(false)).IsError ? 1 : 0;

        static ShellValue RemoveSuffix(ShellValue name, ShellValue suffix)
        {
            if (suffix.IsEmpty || suffix.Bytes.Length >= name.Bytes.Length)
                return name;

            return name.Bytes.Span.EndsWith(suffix.Bytes.Span)
                ? ShellValue.FromBytes(name.Bytes[..^suffix.Bytes.Length])
                : name;
        }
    }
}
