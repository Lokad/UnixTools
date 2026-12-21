using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Formatting;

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

    [Theory]
    [InlineData("-n -n hi", "hi")]
    [InlineData("-nn hi", "hi")]
    [InlineData(@"-enE a\tb", @"a\tb")]
    [InlineData(@"-nE -e a\tb", "a\tb")]
    [InlineData(@"-e -- -n a\tb", "-- -n a\tb\n")]
    [InlineData(@"-enx -e a\tb", "-enx -e a\\tb\n")]
    [InlineData(@"-e - -n a\tb", "- -n a\tb\n")]
    [InlineData(@"-e left \cnext last", "left ")]
    [InlineData(@"-e \x4a\u754C\U0001F600", "J界😀\n")]
    [InlineData(@"-e \0123\123\q\x\u\U\", "S\\123\\q\\x\\u\\U\\\n")]
    public async Task Echo_MeasuresAndWritesBashEscapeSequences(string command, string expected)
    {
        var invocation = BuildInvocation("echo", command.Split(' '));
        var host = new MockFileSystem();
        var tool = Assert.IsType<Echo>(Echo.TryParse(invocation));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(host.GetOutputBytes(FileDescriptor.StdOut).Length, EchoFormatting.GetOutputFormat(invocation.Arguments).Length);
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Echo_PreservesRawBytesAndEscapedNul()
    {
        var invocation = new CommandInvocation("echo",
            [ShellValue.FromText("-e"), ShellValue.FromBytes(new byte[] { 0xff }), ShellValue.FromText(@"\0\0377\c"), ShellValue.FromText("ignored")],
            ShellPath.Root, [], null, null, null);
        var host = new MockFileSystem();
        var tool = Assert.IsType<Echo>(Echo.TryParse(invocation));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(new byte[] { 0xff, 32, 0, 0xff }, host.GetOutputBytes(FileDescriptor.StdOut));
    }

    private static CommandInvocation BuildInvocation(string command, params string[] arguments) =>
        new(command, arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root,
            [], stdIn: null, stdOut: null, stdErr: null);
}
