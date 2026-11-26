using System;
using System.Collections.Generic;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

/// <summary>
/// Contains the execution-plan data structures for the hosted sh command.
/// </summary>
public sealed partial class Sh
{
    /// <summary>
    /// Describes the already-parsed execution mode for a hosted sh invocation.
    /// </summary>
    /// <remarks>
    /// This keeps command-line interpretation separate from execution: the runner only needs to know whether
    /// it should read a file, command string, or stdin, which arguments to expose as $0/$@, and whether the
    /// plan should stop after syntax validation. Completed argument lists and their byte storage
    /// are retained; callers must not mutate them.
    /// </remarks>
    private abstract record ShPlan
    {
        public static ShPlan File(
            bool noExec,
            ResolvedPath scriptPath,
            ShellValue argumentZero,
            IReadOnlyList<ShellValue> arguments) =>
            new FileShPlan(noExec, scriptPath, argumentZero, arguments);

        public static ShPlan Command(
            bool noExec,
            ReadOnlyMemory<byte> command,
            ShellValue argumentZero,
            IReadOnlyList<ShellValue> arguments) =>
            new CommandShPlan(noExec, command, argumentZero, arguments);

        public static ShPlan Stdin(bool noExec, ShellValue argumentZero, IReadOnlyList<ShellValue> arguments) =>
            new StdinShPlan(noExec, argumentZero, arguments);

        public static ShPlan Help() =>
            new HelpShPlan();

        public static ShPlan Version() =>
            new VersionShPlan();

        public static ShPlan Error(string message) =>
            Error(Utf8Text.Encode(message));

        public static ShPlan Error(ReadOnlyMemory<byte> message) =>
            Error(message, new CommandExecutionResult.Completed(2));

        public static ShPlan Error(ReadOnlyMemory<byte> message, CommandExecutionResult result) =>
            new ErrorShPlan(message, result);
    }

    private abstract record ExecutableShPlan(
        bool NoExec,
        ShellValue ArgumentZero,
        IReadOnlyList<ShellValue> PositionalArguments) : ShPlan;

    private sealed record FileShPlan(
        bool NoExec,
        ResolvedPath ScriptPath,
        ShellValue ArgumentZero,
        IReadOnlyList<ShellValue> PositionalArguments)
        : ExecutableShPlan(NoExec, ArgumentZero, PositionalArguments);

    private sealed record DirectFileShPlan(
        ResolvedPath ScriptPath,
        ShellValue ArgumentZero,
        IReadOnlyList<ShellValue> PositionalArguments)
        : ExecutableShPlan(false, ArgumentZero, PositionalArguments);

    private sealed record CommandShPlan(
        bool NoExec,
        ReadOnlyMemory<byte> CommandText,
        ShellValue ArgumentZero,
        IReadOnlyList<ShellValue> PositionalArguments)
        : ExecutableShPlan(NoExec, ArgumentZero, PositionalArguments);

    private sealed record StdinShPlan(
        bool NoExec,
        ShellValue ArgumentZero,
        IReadOnlyList<ShellValue> PositionalArguments)
        : ExecutableShPlan(NoExec, ArgumentZero, PositionalArguments);

    private sealed record HelpShPlan : ShPlan;

    private sealed record VersionShPlan : ShPlan;

    private sealed record ErrorShPlan(ReadOnlyMemory<byte> Message, CommandExecutionResult Result) : ShPlan;
}
