using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

public sealed partial class Sh
{
    // Shared registration policy; script parsing, inherited evaluation and launch errors stay in Sh.
    internal static ICommandPathHandler CommandPaths { get; } = new ScriptPathHandler();

    // A capture/open failure may concern a selected storage resource rather than the command path.
    // Only entry-kind rejection or path inspection can establish absence or invalid traversal.
    private static OperationErrorKind GetScriptPathFailureKind(FilePathResolutionResult resolved)
    {
        if (resolved.File?.Snapshot != null)
            return OperationErrorKind.Unknown;
        if (resolved.File?.Outcome == FileSnapshotOutcome.NotFile)
            return resolved.File.Error.GetValueOrDefault().Kind;
        return resolved.Error?.Kind
            ?? (resolved.Info.Kind == FilePathKind.Missing
                ? resolved.File?.Error?.Kind ?? OperationErrorKind.Unknown : OperationErrorKind.Unknown);
    }

    private sealed class ScriptPathHandler : ICommandPathHandler
    {
        public bool IsPathInvocation(string commandName) => commandName.Contains('/', StringComparison.Ordinal);

        public async Task<CommandLookupResult> ResolveAsync(
            IShellHost host,
            string commandName,
            ShellPath currentDirectory,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!FitsDirectPathLimits(commandName, currentDirectory))
                return new CommandLookupResult.Missing();

            if (!PathResolution.TryResolveReadArgument(commandName, currentDirectory, out var scriptPath))
                return new CommandLookupResult.Missing();

            var resolved = await host.ResolveFileAsync(scriptPath.Lookup, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (resolved.File?.Snapshot is not { } snapshot)
            {
                var error = resolved.File?.Error ?? resolved.Error ?? new OperationError("Cannot open file\n");
                return resolved.File?.Outcome == FileSnapshotOutcome.NotFile
                    || GetScriptPathFailureKind(resolved) is OperationErrorKind.NotFound or OperationErrorKind.NotDirectory or OperationErrorKind.IsDirectory
                    ? new CommandLookupResult.Missing()
                    : new CommandLookupResult.Failed(error);
            }
            var opened = await host.OpenReadAsync(snapshot, FileReadOpenMode.Deferred, cancellationToken).ConfigureAwait(false);
            if (opened.FileDescriptor is not { } descriptor)
                return new CommandLookupResult.Failed(opened.Error.GetValueOrDefault());

            var operationFailed = true;
            OperationError? closeError = null;
            CommandLookupResult result;
            try
            {
                using var scriptMemory = host.MemoryBudget.CreateScope();
                var read = await ReadScriptBytesAsync(host, descriptor, scriptMemory, cancellationToken).ConfigureAwait(false);
                result = read switch
                {
                    BoundedReadResult.Complete complete => IsSupportedScriptContent(complete.Content.Span)
                        ? new CommandLookupResult.Found(commandName) : new CommandLookupResult.Missing(),
                    BoundedReadResult.TooLarge => new CommandLookupResult.Missing(),
                    BoundedReadResult.Failed failed => new CommandLookupResult.Failed(failed.Failure.Error.GetValueOrDefault()),
                    _ => throw new InvalidOperationException("Unexpected script read result.")
                };
                operationFailed = result is CommandLookupResult.Failed;
            }
            finally
            {
                closeError = await host.CloseOwnedDescriptorAsync(descriptor, operationFailed).ConfigureAwait(false);
            }
            return closeError is { } failure ? new CommandLookupResult.Failed(failure) : result;
        }

        public Task<CommandExecutionResult> ExecuteAsync(
            IShellHost host, CommandInvocation invocation,
            CommandLaunchFailureReporting failureReporting, CancellationToken cancellationToken) =>
            ParsePathInvocation(invocation).ExecuteCommandAsync(host, failureReporting, cancellationToken);
    }
}
