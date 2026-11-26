using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools;

/// <summary>Immutable selection of commands available to a <see cref="BasicShellHost"/>.</summary>
public sealed class ShellToolRegistry
{
    internal const string VirtualExecutableDirectory = "/usr/bin/";

    private readonly IReadOnlyDictionary<string, Func<BasicShellHost, CommandInvocation, IShellTool>> _factories;

    private readonly PathCommandRegistration? _commandPaths;

    private sealed record PathCommandRegistration(string RequiredToolName, ICommandPathHandler Handler);

    private ShellToolRegistry(
        IReadOnlyDictionary<string, Func<BasicShellHost, CommandInvocation, IShellTool>> factories,
        PathCommandRegistration? commandPaths)
    {
        _factories = factories;
        _commandPaths = commandPaths is not null && factories.ContainsKey(commandPaths.RequiredToolName)
            ? commandPaths : null;
    }

    /// <summary>No host commands. Shell language constructs remain available in the evaluator.</summary>
    public static ShellToolRegistry Empty { get; } = new(
        new Dictionary<string, Func<BasicShellHost, CommandInvocation, IShellTool>>(StringComparer.Ordinal), null);

    internal ICommandPathHandler? CommandPaths => _commandPaths?.Handler;

    /// <summary>Returns only the named registrations. Names are case-sensitive, bare command names.</summary>
    /// <exception cref="ArgumentException">A name is unregistered or repeated.</exception>
    public ShellToolRegistry Select(params string[] names)
    {
        var selected = new Dictionary<string, Func<BasicShellHost, CommandInvocation, IShellTool>>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            if (!_factories.TryGetValue(name, out var factory))
                throw new ArgumentException($"Shell tool '{name}' is not registered.", nameof(names));
            selected.Add(name, factory);
        }
        return new ShellToolRegistry(selected, _commandPaths);
    }

    /// <summary>Returns a registry without the named registrations. Aliases are removed individually.</summary>
    /// <exception cref="ArgumentException">A name is unregistered or repeated.</exception>
    public ShellToolRegistry Without(params string[] names)
    {
        var remaining = new Dictionary<string, Func<BasicShellHost, CommandInvocation, IShellTool>>(_factories, StringComparer.Ordinal);
        foreach (var name in names)
        {
            if (!remaining.Remove(name))
                throw new ArgumentException($"Shell tool '{name}' is not registered or was already removed.", nameof(names));
        }
        return new ShellToolRegistry(remaining, _commandPaths);
    }

    /// <summary>
    /// Returns a registry with additional commands, copying the supplied dictionary.
    /// Factories receive the executing host and a bare command name, including for /usr/bin/ invocations.
    /// </summary>
    /// <exception cref="ArgumentException">A name is empty, contains a slash or NUL, or is already registered.</exception>
    public ShellToolRegistry WithCustomTools(
        IReadOnlyDictionary<string, Func<BasicShellHost, CommandInvocation, IShellTool>> factories)
    {
        var combined = new Dictionary<string, Func<BasicShellHost, CommandInvocation, IShellTool>>(_factories, StringComparer.Ordinal);
        foreach (var (name, factory) in factories)
        {
            if (name.Length == 0 || name.Contains('/') || name.Contains('\0'))
                throw new ArgumentException($"Shell tool '{name}' must be a bare command name.", nameof(factories));
            if (!combined.TryAdd(name, factory))
                throw new ArgumentException($"Shell tool '{name}' is already registered.", nameof(factories));
        }
        return new ShellToolRegistry(combined, _commandPaths);
    }

    /// <summary>
    /// Returns a registry with a handler for command paths not resolved by named tools.
    /// Removing the required tool also removes this handler; adding the name again does not restore it.
    /// </summary>
    /// <exception cref="ArgumentException">The required tool is not registered.</exception>
    /// <exception cref="InvalidOperationException">A command-path handler is already registered.</exception>
    public ShellToolRegistry WithCommandPaths(string requiredToolName, ICommandPathHandler handler)
    {
        if (!_factories.ContainsKey(requiredToolName))
            throw new ArgumentException($"Shell tool '{requiredToolName}' is not registered.", nameof(requiredToolName));
        if (_commandPaths is not null)
            throw new InvalidOperationException("A command-path handler is already registered.");
        return new ShellToolRegistry(_factories, new PathCommandRegistration(requiredToolName, handler));
    }

    /// <summary>Accepts a registered bare name or its canonical virtual path without constructing a tool.</summary>
    internal bool TryResolveName(string commandName, [NotNullWhen(true)] out string? registryName)
    {
        registryName = commandName.StartsWith(VirtualExecutableDirectory, StringComparison.Ordinal)
            ? commandName[VirtualExecutableDirectory.Length..]
            : commandName;
        if (_factories.ContainsKey(registryName))
            return true;
        registryName = null;
        return false;
    }

    internal bool TryCreateTool(
        BasicShellHost host,
        CommandInvocation invocation,
        [NotNullWhen(true)] out IShellTool? tool)
    {
        if (!TryResolveName(invocation.CommandName, out var name))
        {
            tool = null;
            return false;
        }
        tool = _factories[name](host, invocation.CommandName == name ? invocation : invocation.WithCommandName(name));
        return true;
    }
}
