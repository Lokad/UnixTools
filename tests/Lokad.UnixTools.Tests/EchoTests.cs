using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class EchoTests
{
    [Fact]
    public async Task Echo_ToNullDeviceHonorsCancellation()
    {
        var host = new TestOperationVisitor([]);
        var invocation = new CommandInvocation("echo", [ShellValue.FromText("hello")], currentDirectory: ShellPath.Root, [], null,
            FileDescriptor.ForWritableDevNull(WritableFileOpenMode.WriteTruncate), null);
        var tool = Assert.IsType<Echo>(Echo.TryParse(invocation));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => tool.ExecuteAsync(host, new CancellationToken(canceled: true)));
    }

    [Fact]
    public async Task Echo_PrintsArgumentsWithNewline()
    {
        var fileSystem = new MockFileSystem();

        var tool = Assert.IsType<Echo>(Echo.TryParse(BuildInvocation("echo", "hello", "world")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("hello world\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Echo_PrintsEmptyLineWhenNoArguments()
    {
        var fileSystem = new MockFileSystem();

        var tool = Assert.IsType<Echo>(Echo.TryParse(BuildInvocation("echo")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Echo_LeadingDashN_SuppressesTrailingNewline()
    {
        var fileSystem = new MockFileSystem();

        var tool = Assert.IsType<Echo>(Echo.TryParse(BuildInvocation("echo", "-n", "hello", "world")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("hello world", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Echo_DashNAfterFirstArgument_IsLiteral()
    {
        var fileSystem = new MockFileSystem();

        var tool = Assert.IsType<Echo>(Echo.TryParse(BuildInvocation("echo", "hello", "-n")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("hello -n\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Echo_UsesStdOutOverride()
    {
        var fileSystem = new MockFileSystem();

        var invocation = BuildInvocation("echo", "hi");
        var overrideInvocation = new CommandInvocation(
            invocation.CommandName,
            invocation.Arguments,
            currentDirectory: invocation.CurrentDirectory, invocation.Environment,
            stdOut: 5, stdIn: null, stdErr: null);

        var tool = Assert.IsType<Echo>(Echo.TryParse(overrideInvocation));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("hi\n", fileSystem.GetOutput(5));
    }

    /// <summary>
    /// Builds a command invocation with UTF-8 encoded arguments for tool tests.
    /// </summary>
    private static CommandInvocation BuildInvocation(string command, params string[] arguments)
    {
        var argumentBytes = new List<string>(arguments.Length);
        for (var index = 0; index < arguments.Length; index++)
        {
            argumentBytes.Add(arguments[index]);
        }

        return new CommandInvocation(command, argumentBytes.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
    }

    /// <summary>
    /// Passes through a string value for test inputs.
    /// </summary>
    private static string Utf8(string value) => value;
}
