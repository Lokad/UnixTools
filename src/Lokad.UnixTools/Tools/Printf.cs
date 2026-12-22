using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Formatting;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

/// <summary>Provides printf to host-launched commands such as xargs and find -exec.</summary>
public sealed class Printf : IShellTool
{
    private static readonly ReadOnlyMemory<byte> HelpText = Utf8Text.Encode(
        "Usage: printf [--] format [arguments]\n" +
        "Format and print arguments, reusing the format until all arguments are consumed.\n" +
        "Integer arguments accept 0b binary, leading-zero octal and 0x hexadecimal prefixes.\n" +
        "Shell variable assignment (-v and %n) is not available in this command.\n");

    private readonly CommandInvocation _invocation;
    private readonly int _formatIndex;

    private Printf(CommandInvocation invocation, int formatIndex)
    {
        _invocation = invocation;
        _formatIndex = formatIndex;
    }

    /// <summary>Parses a hosted printf invocation without shell evaluation.</summary>
    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (invocation.CommandName != "printf")
            return null;

        var arguments = invocation.Arguments;
        if (arguments.Count == 1 && arguments[0].Bytes.Span.SequenceEqual("--help"u8))
            return new TextToolHelp(HelpText, invocation.StdOut, failureExitCode: 1);

        // printf operands may begin with '-'; only a leading '--' is consumed.
        var formatIndex = arguments.Count > 0 && arguments[0].Bytes.Span.SequenceEqual("--"u8) ? 1 : 0;
        if (formatIndex == arguments.Count)
            return new Error(Utf8Text.Encode("printf: usage: printf [--] format [arguments]\n"), invocation, 1);

        return new Printf(invocation, formatIndex);
    }

    /// <inheritdoc />
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var arguments = _invocation.Arguments;
        var values = new ShellValue[arguments.Count - _formatIndex - 1];
        for (var i = 0; i < values.Length; i++)
            values[i] = arguments[_formatIndex + i + 1];

        using var outputMemory = host.MemoryBudget.CreateScope();
        var result = PrintfFormatting.EvaluateCommand(arguments[_formatIndex], values, outputMemory);
        if (result.Diagnostics.Count > 0)
        {
            var diagnostics = ByteMemoryBuilder.CreateUnaccounted(0);
            foreach (var diagnostic in result.Diagnostics)
                diagnostics.Append("printf: "u8).Append(diagnostic.Bytes).Append((byte)'\n');

            var errorStatus = await host.WriteAsync(_invocation.StdErr, diagnostics.ToMemory(), cancellationToken)
                .ConfigureAwait(false);
            if (errorStatus.IsError || (_invocation.StdOut == _invocation.StdErr && !errorStatus.CanAcceptMore))
                return errorStatus.IsError ? 1 : result.ExitCode;
        }

        var status = (await host.WriteAsync(_invocation.StdOut, result.Output, cancellationToken).ConfigureAwait(false)).IsError ? 1 : 0;
        return status != 0 ? status : result.ExitCode;
    }
}
