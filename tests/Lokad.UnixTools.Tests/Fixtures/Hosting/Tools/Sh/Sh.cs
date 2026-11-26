using ShellEvaluationStartup = Lokad.Bash.ShellEvaluationStartup;
using Engine = Lokad.Bash.Engine;
using System;
using Lokad.UnixTools.Examples;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.Bash.Syntax;
using ShellEvaluation = Lokad.Bash.Evaluation.Evaluation;
using ShellParser = Lokad.Bash.Syntax.Parser;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

/// <summary>
/// Executes Lokad.UnixTools scripts through a hosted sh-shaped command.
/// </summary>
public sealed partial class Sh : IShellTool
{
    private static readonly ReadOnlyMemory<byte> HelpText = Utf8Text.Encode(
        """
        Usage: sh [--help] [--version]
               sh [-n] file [args...]
               sh [-n] -c command [name [args...]]
               sh [-n] -s [args...]

        Supported options:
          -c command    execute command string
          -s            read script from standard input
          -n            parse only; do not execute
          -l            accepted as a no-op for sh -lc compatibility
          -o noexec     parse only; same as -n
          --            stop option parsing
          --help        display this help and exit
          --version     display version and exit

        Unsupported shell options fail explicitly with exit code 2.
        """
        + "\n");

    private static readonly ReadOnlyMemory<byte> VersionText = Utf8Text.Encode("Lokad.UnixTools sh\n");

    private static readonly IReadOnlyList<ShellValue> NoArguments = [];
    private static readonly ShellValue DefaultArgumentZero = ShellValue.FromText("sh");

    private readonly CommandInvocation _command;
    private readonly ShPlan _plan;

    private Sh(CommandInvocation command, ShPlan plan)
    {
        _command = command;
        _plan = plan;
    }

    /// <summary>
    /// Returns a hosted sh tool for sh-like invocations.
    /// </summary>
    public static IShellTool? TryParse(CommandInvocation invocation)
    {
        if (!IsShName(invocation.CommandName))
        {
            return null;
        }

        if (!invocation.TryChargeArgumentCopies(out var error))
            return new Sh(invocation, ShPlan.Error(error));
        var parser = new ShOptionParser(invocation.Arguments, invocation.CurrentDirectory,
            BashHostAdapter.InterpreterInvocation(invocation).ArgumentZeroOverride is { } argumentZero
                ? ShellValue.FromBytes(argumentZero.Bytes) : DefaultArgumentZero);
        return new Sh(invocation, parser.Parse());

        static bool IsShName(string name) =>
            name is "sh" or "bash"
            || name.EndsWith("/sh", StringComparison.Ordinal)
            || name.EndsWith("/bash", StringComparison.Ordinal);
    }

    /// <summary>
    /// Creates a hosted shell plan for a command already known to name a VFS path directly.
    /// </summary>
    internal static Sh ParsePathInvocation(CommandInvocation invocation)
    {
        if (!FitsDirectPathLimits(invocation.CommandName, invocation.CurrentDirectory))
            return new Sh(invocation, ShPlan.Error(
                Utf8Text.Encode($"{invocation.CommandName}: {PathResolution.PathLimitMessage}\n"),
                new CommandExecutionResult.NotExecutable(new OperationError(PathResolution.PathLimitMessage + "\n"))));

        if (!PathResolution.TryResolveReadArgument(
                invocation.CommandName,
                invocation.CurrentDirectory,
                out var script))
        {
            return new Sh(
                invocation,
                ShPlan.Error(
                    Utf8Text.Encode($"{invocation.CommandName}: No such file or directory\n"),
                    new CommandExecutionResult.NotFound()));
        }

        if (!invocation.TryChargeArgumentCopies(out var error))
            return new Sh(invocation, ShPlan.Error(error, new CommandExecutionResult.Completed(2)));

        return new Sh(
            invocation,
            new DirectFileShPlan(script, ShellValue.FromText(invocation.CommandName),
                invocation.Arguments));
    }

    /// <summary>
    /// Executes the selected hosted sh plan.
    /// </summary>
    public async Task<int> ExecuteAsync(IShellHost host, CancellationToken cancellationToken)
    {
        var result = await ExecuteCommandAsync(host, CommandLaunchFailureReporting.Host, cancellationToken)
            .ConfigureAwait(false);
        return result.ShellExitCode;
    }

    /// <summary>Preserves launch failures separately from an executed script's exit status.</summary>
    internal async Task<CommandExecutionResult> ExecuteCommandAsync(
        IShellHost host,
        CommandLaunchFailureReporting failureReporting,
        CancellationToken cancellationToken)
    {
        switch (_plan)
        {
            case HelpShPlan:
                return new CommandExecutionResult.Completed(
                    ((await host.WriteAsync(_command.StdOut, HelpText, cancellationToken).ConfigureAwait(false)).IsError ? 1 : 0));

            case VersionShPlan:
                return new CommandExecutionResult.Completed(
                    ((await host.WriteAsync(_command.StdOut, VersionText, cancellationToken).ConfigureAwait(false)).IsError ? 1 : 0));

            case ErrorShPlan error:
                if (error.Result is CommandExecutionResult.Completed
                    || failureReporting == CommandLaunchFailureReporting.Host)
                    await host.WriteAsync(_command.StdErr, error.Message, cancellationToken).ConfigureAwait(false);
                return error.Result;
        }

        // Source and child-local values survive through execution and descriptor cleanup.
        using var executionMemory = host.MemoryBudget.CreateScope();
        ScriptReadResult sourceResult;
        try
        {
            sourceResult = _plan switch
            {
                CommandShPlan command => ScriptReadResult.Success(command.CommandText),
                StdinShPlan => await ReadScriptSourceAsync(host, _command.StdIn, executionMemory, cancellationToken).ConfigureAwait(false),
                FileShPlan file => await ReadScriptFileAsync(
                        host,
                        file.ScriptPath,
                        ScriptFileMode.InterpreterOperand,
                        failureReporting,
                        executionMemory,
                        cancellationToken)
                    .ConfigureAwait(false),
                DirectFileShPlan file => await ReadScriptFileAsync(
                        host,
                        file.ScriptPath,
                        ScriptFileMode.DirectInvocation,
                        failureReporting,
                        executionMemory,
                        cancellationToken)
                    .ConfigureAwait(false),
                _ => throw new InvalidOperationException("Unsupported sh execution plan.")
            };
        }
        catch (SyntaxException exception)
        {
            return await ReportSyntaxFailureAsync(exception.Error).ConfigureAwait(false);
        }

        if (sourceResult.Source is not { } source)
            return sourceResult.Result;

        if (!ShellParser.TryParse(source, out var parsed, out var syntaxError))
            return await ReportSyntaxFailureAsync(syntaxError).ConfigureAwait(false);

        if (_plan is not ExecutableShPlan executable)
        {
            throw new InvalidOperationException("Unsupported sh execution plan.");
        }

        var interpreterInvocation = BashHostAdapter.InterpreterInvocation(_command);
        if (!TryParseExportedFunctions(out var functions))
        {
            await host.WriteAsync(_command.StdErr, "sh: invalid exported function payload\n"u8.ToArray(), cancellationToken).ConfigureAwait(false);
            return new CommandExecutionResult.Completed(2);
        }

        if (executable.NoExec)
        {
            return new CommandExecutionResult.Completed(0);
        }

        // The child shares the root allowance, but its discarded variables must not stay charged to the host.
        var evaluation = ShellEvaluationStartup.CreateInherited(interpreterInvocation, parsed,
            BashHostAdapter.AdaptValue(executable.ArgumentZero),
            executable.PositionalArguments.Select(BashHostAdapter.AdaptValue).ToArray());
        foreach (var function in functions)
        {
            if (function.Name.CanExport)
                evaluation.SetExportedFunction(function);
            else
            {
                using var message = new ByteMemoryBuilder(0, host.MemoryBudget);
                message.Append(Utf8Text.Encode(_command.CommandName))
                    .Append(": error importing function definition for `"u8).Append(function.Name.Value.Bytes)
                    .Append("'\n"u8);
                await host.WriteAsync(_command.StdErr, message.ToMemory(), cancellationToken).ConfigureAwait(false);
            }
        }

        var result = await new Engine().RunAsync(evaluation, host.ForBash(), BashHostAdapter.AdaptMemory(executionMemory), cancellationToken).ConfigureAwait(false);
        return new CommandExecutionResult.Completed(result.ExitCode);

        async Task<CommandExecutionResult> ReportSyntaxFailureAsync(SyntaxError failure)
        {
            await host.WriteAsync(_command.StdErr, Utf8Text.EncodeLine(failure.ToDiagnosticMessage()), cancellationToken)
                .ConfigureAwait(false);
            return new CommandExecutionResult.Completed(2);
        }

        bool TryParseExportedFunctions(out IReadOnlyList<FunctionDefinition> definitions)
        {
            definitions = [];
            var result = new List<FunctionDefinition>();
            var names = new HashSet<Lokad.Bash.ShellValue>();
            var remaining = Lokad.Bash.Commands.ExportedFunction.MaximumSourceBytes;
            foreach (var exported in interpreterInvocation.Functions)
            {
                if (exported.Source.IsEmpty || exported.Source.Length > remaining)
                    return false;
                remaining -= exported.Source.Length;
            }
            foreach (var exported in interpreterInvocation.Functions)
            {
                if (exported.Source.Span.Contains((byte)0))
                    return false;
                if (!ShellParser.TryParse(exported.Source, out var imported, out _))
                    return false;
                if (imported.Commands.Count != 1 || imported.Commands[0] is not FunctionDefinition definition
                    || definition.Name.Syntax.HasFlag(FunctionNameSyntax.Invalid) || !names.Add(definition.Name.Value))
                    return false;
                result.Add(definition);
            }
            definitions = result;
            return true;
        }
    }

    private async Task<ScriptReadResult> ReadScriptFileAsync(
        IShellHost host,
        ResolvedPath scriptPath,
        ScriptFileMode mode,
        CommandLaunchFailureReporting failureReporting,
        IMemoryBudget scriptMemory,
        CancellationToken cancellationToken)
    {
        var resolved = await host.ResolveFileAsync(scriptPath.Lookup, cancellationToken).ConfigureAwait(false);
        var opened = resolved.File?.Snapshot is { } snapshot
            ? await host.OpenReadAsync(snapshot, FileReadOpenMode.Deferred, cancellationToken).ConfigureAwait(false)
            : FileOpenResult.Failed(resolved.File?.Error ?? resolved.Error ?? new OperationError("Cannot open file\n"));
        if (opened.FileDescriptor is not { } descriptor)
        {
            if (mode == ScriptFileMode.DirectInvocation)
                return await ReportDirectFailureAsync(opened.Error.GetValueOrDefault(),
                    pathMissing: GetScriptPathFailureKind(resolved) == OperationErrorKind.NotFound).ConfigureAwait(false);

            var error = resolved.Error == null && resolved.Info.Kind is FilePathKind.Missing or FilePathKind.Directory
                && resolved.File?.Outcome == FileSnapshotOutcome.NotFile
                ? Utf8Text.Encode($"sh: {Utf8Text.Decode(scriptPath.Display)}: {resolved.File?.Error?.Message}")
                : opened.Error.HasValue
                ? Utf8Text.Encode($"sh: {opened.Error.Value.Message}")
                : FormatPathError(scriptPath.Display);
            await host.WriteAsync(_command.StdErr, error, cancellationToken)
                .ConfigureAwait(false);
            return ScriptReadResult.Failure(new CommandExecutionResult.Completed(2));
        }

        Exception? failure = null;
        OperationError? closeError = null;
        ScriptReadResult scriptResult = default;
        try
        {
            scriptResult = await ReadOpenedScriptAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            failure = exception;
            throw;
        }
        finally
        {
            closeError = await host.CloseOwnedDescriptorAsync(descriptor, operationFailed: failure != null || scriptResult.Source == null).ConfigureAwait(false);
        }
        if (closeError is { } closeFailure)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (mode == ScriptFileMode.DirectInvocation)
                return await ReportDirectFailureAsync(closeFailure, pathMissing: false).ConfigureAwait(false);
            await host.WriteAsync(_command.StdErr, ShellToolErrors.FormatPathError("sh", scriptPath.Display, closeFailure), cancellationToken).ConfigureAwait(false);
            return ScriptReadResult.Failure(new CommandExecutionResult.Completed(2));
        }
        return scriptResult;

        async Task<ScriptReadResult> ReadOpenedScriptAsync()
        {
            if (mode == ScriptFileMode.DirectInvocation)
            {
                var read = await ReadScriptBytesAsync(host, descriptor, scriptMemory, cancellationToken).ConfigureAwait(false);
                if (read is BoundedReadResult.TooLarge)
                    throw new SyntaxException(new SyntaxError(ShellParser.ScriptSizeLimitMessage, 0));
                if (read is BoundedReadResult.Failed failed)
                    return await ReportDirectFailureAsync(failed.Failure.Error.GetValueOrDefault(), pathMissing: false).ConfigureAwait(false);
                if (read is BoundedReadResult.Complete complete && IsSupportedScriptContent(complete.Content.Span))
                    return ScriptReadResult.Success(complete.Content);

                return await ReportDirectFailureAsync(
                    new OperationError("cannot execute: unsupported shell script\n"), pathMissing: false).ConfigureAwait(false);
            }

            return await ReadScriptSourceAsync(host, descriptor, scriptMemory, cancellationToken).ConfigureAwait(false);
        }

        async Task<ScriptReadResult> ReportDirectFailureAsync(OperationError error, bool pathMissing)
        {
            CommandExecutionResult result = pathMissing
                ? new CommandExecutionResult.NotFound()
                : new CommandExecutionResult.NotExecutable(error);
            if (failureReporting == CommandLaunchFailureReporting.Host)
                await host.WriteAsync(
                        _command.StdErr,
                        ShellToolErrors.FormatPathError(scriptPath.Display, error),
                        cancellationToken)
                    .ConfigureAwait(false);
            return ScriptReadResult.Failure(result);
        }
    }

    // Bound normalization before it materializes directory checkpoints. Apply the same
    // 4096-character / 64-component limits as archive paths, including the relative base.
    private static bool FitsDirectPathLimits(string commandName, ShellPath currentDirectory) =>
        PathResolution.FitsPathLimits(
            commandName.StartsWith('/') ? ReadOnlySpan<char>.Empty : currentDirectory.Path.AsSpan(),
            commandName);

    private static bool IsSupportedScriptContent(ReadOnlySpan<byte> content)
    {
        var newline = content.IndexOf((byte)'\n');
        var firstLine = newline < 0 ? content : content[..newline];
        return HasSupportedShebang(firstLine)
               && !content.Contains((byte)0)
               && System.Text.Unicode.Utf8.IsValid(content);

        static bool HasSupportedShebang(ReadOnlySpan<byte> firstLine)
        {
            return firstLine.SequenceEqual("#!/bin/sh"u8)
                   || firstLine.SequenceEqual("#!/usr/bin/env sh"u8);
        }
    }

    /// <summary>Bounds raw reads before decoding, including a script with no line terminator.</summary>
    private static ValueTask<BoundedReadResult> ReadScriptBytesAsync(
        IShellHost host,
        FileDescriptor descriptor,
        IMemoryBudget scriptMemory,
        CancellationToken cancellationToken) =>
        host.TryReadAllBytesAsync(descriptor, ShellParser.MaximumScriptBytes, static _ => { }, scriptMemory, cancellationToken);

    private static async ValueTask<ScriptReadResult> ReadScriptSourceAsync(
        IShellHost host,
        FileDescriptor descriptor,
        IMemoryBudget scriptMemory,
        CancellationToken cancellationToken)
    {
        var read = await ReadScriptBytesAsync(host, descriptor, scriptMemory, cancellationToken).ConfigureAwait(false);
        var content = read switch
        {
            BoundedReadResult.Complete complete => complete.Content,
            BoundedReadResult.Failed { Failure.Error: { } error } => throw new ShellDescriptorReadException(error),
            _ => throw new SyntaxException(new SyntaxError(ShellParser.ScriptSizeLimitMessage, 0))
        };
        return ScriptReadResult.Success(content);
    }

    private static ReadOnlyMemory<byte> FormatPathError(ReadOnlyMemory<byte> path)
    {
        var prefix = Utf8Text.Encode("sh: ");
        var suffix = Utf8Text.Encode(": No such file or directory\n");
        var buffer = new byte[prefix.Length + path.Length + suffix.Length];
        var offset = 0;
        prefix.CopyTo(buffer.AsMemory(offset));
        offset += prefix.Length;
        path.CopyTo(buffer.AsMemory(offset));
        offset += path.Length;
        suffix.CopyTo(buffer.AsMemory(offset));
        return buffer;
    }

    private readonly record struct ScriptReadResult(ReadOnlyMemory<byte>? Source, CommandExecutionResult Result)
    {
        public static ScriptReadResult Success(ReadOnlyMemory<byte> source) => new(source, new CommandExecutionResult.Completed(0));

        public static ScriptReadResult Failure(CommandExecutionResult result) => new(null, result);
    }

    private enum ScriptFileMode
    {
        InterpreterOperand,
        DirectInvocation
    }
}
