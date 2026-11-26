using System;
using System.Collections.Generic;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools;

/// <summary>Composes standard utilities with Bash aliases and direct VFS script launching.</summary>
public static class StandardShellTools
{
    /// <summary>All standard tools. Select or remove registrations to restrict host commands.</summary>
    public static ShellToolRegistry Registry { get; }

    static StandardShellTools()
    {
        Registry = ShellToolRegistry.Empty.WithCustomTools(
            UnixToolRegistry.CreateAll(UnixToolOptions.Default.WithRegexEngine(
                Examples.PcreNetUnixRegexEngine.Instance)).Factories.ToDictionary(
                static pair => pair.Key,
                static pair => new Func<BasicShellHost, CommandInvocation, IShellTool>((_, invocation) => pair.Value(invocation))))
            .WithCustomTools(
            new Dictionary<string, Func<BasicShellHost, CommandInvocation, IShellTool>>(StringComparer.Ordinal)
            {
                ["bash"] = CreateShell,
                ["sh"] = CreateShell
            }).WithCommandPaths("sh", Sh.CommandPaths);

        static IShellTool CreateShell(BasicShellHost _, CommandInvocation invocation) =>
            Sh.TryParse(invocation)
            ?? throw new InvalidOperationException($"The registered shell tool '{invocation.CommandName}' rejected its command name.");
    }
}
