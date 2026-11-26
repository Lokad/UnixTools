using System;
using System.Runtime.CompilerServices;
using Lokad.UnixTools.Examples;
using RunResult = Lokad.Bash.RunResult;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.Bash.Syntax;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools;

/// <summary>
/// Parses and executes Bash scripts through a shell host.
/// </summary>
public static class BashHostExtensions
{
    private static readonly ConditionalWeakTable<IShellHost, BashHostAdapter> Adapters = new();

    internal static BashHostAdapter ForBash(this IShellHost host) =>
        Adapters.GetValue(host, static value => new BashHostAdapter(value,
            value as IBashHostStreams ?? throw new ArgumentException("The test host must provide Bash streams."),
            ShellTiming.System));

    /// <summary>
    /// Parses and executes a script using the provided host.
    /// </summary>
    /// <param name="host">The shell host to execute operations.</param>
    /// <param name="script">The script to parse and run.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <param name="options"> Additional configuration options. </param>
    /// <returns>The final run result.</returns>
    public static Task<RunResult> RunAsync(
        this IShellHost host,
        string script,
        CancellationToken cancellationToken,
        EvaluationOptions? options = null) =>
        RunCoreAsync(host, script, cancellationToken, options ?? EvaluationOptions.Default, parentInvocation: null);

    /// <summary>Parses and executes a script on a new host with its caller's expansion work allowance.</summary>
    /// <remarks>
    /// Uses the supplied host's standard descriptors and the supplied evaluation options.
    /// The parent supplies the shared expansion work allowance; the new host supplies its memory scope.
    /// Parent descriptors and environment are not imported.
    /// </remarks>
    public static Task<RunResult> RunOnNewHostAsync(
        this IShellHost host,
        string script,
        CommandInvocation parentInvocation,
        CancellationToken cancellationToken,
        EvaluationOptions options) =>
        RunCoreAsync(host, script, cancellationToken, options, parentInvocation);

    private static Task<RunResult> RunCoreAsync(
        IShellHost host,
        string script,
        CancellationToken cancellationToken,
        EvaluationOptions options,
        CommandInvocation? parentInvocation) =>
        Lokad.Bash.BashScript.RunAsync(host.ForBash(), script, options,
            parentInvocation is null ? null : BashHostAdapter.InterpreterInvocation(parentInvocation), cancellationToken);
}
