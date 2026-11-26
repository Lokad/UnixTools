using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools;

/// <summary>Resolves and executes command paths after named registry lookup fails.</summary>
/// <remarks>Registries share handlers across hosts and concurrent commands; retain no invocation state.</remarks>
public interface ICommandPathHandler
{
    /// <summary>Identifies path invocations this handler owns, including missing or unsupported files.</summary>
    bool IsPathInvocation(string commandName);

    /// <summary>
    /// Resolves a handled path without executing it or emitting diagnostics. Return Missing for established
    /// unavailability and Failed for expected lookup, open, read or close failures, preserving provider detail.
    /// Use the supplied host and working directory and release all opened handles. Cancellation and unexpected
    /// exceptions propagate. Found describes current availability, without guaranteeing a later launch.
    /// </summary>
    Task<CommandLookupResult> ResolveAsync(
        IShellHost host, string commandName, ShellPath currentDirectory, CancellationToken cancellationToken);

    /// <summary>
    /// Executes a handled path, preserving the invocation's arguments, environment and inherited state.
    /// Return launch failures separately from completed statuses; report launch diagnostics only when requested.
    /// Honor cancellation. The host owns command monitoring and cleanup of invocation-owned descriptors.
    /// </summary>
    Task<CommandExecutionResult> ExecuteAsync(
        IShellHost host, CommandInvocation invocation,
        CommandLaunchFailureReporting failureReporting, CancellationToken cancellationToken);
}
