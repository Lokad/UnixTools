using System.Runtime.InteropServices;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.ContentAddr.Memory;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.Bash.Syntax;
using Lokad.UnixTools.Tests.EndToEnd;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed class ByteEchoTests
{

    [Fact]
    public async Task HostedEchoRefusesOversizedOutputAndReleasesSuccessfulOutput()
    {
        const int AllowanceBytes = 1024;
        const int SmallValueBytes = 128;
        const int Repetitions = 8;
        var governor = new MemoryGovernor(AllowanceBytes);
        await using var host = new BasicShellHost(EndToEndHarness.BuildTree([]), StandardShellTools.Registry,
            new MemoryStore(), ShellCaptureLimits.Standard, governor);
        var baseline = governor.ReservedBytes;

        Assert.Equal(1, await EchoAsync(new byte[AllowanceBytes]));
        Assert.Contains("shared memory budget exhausted", host.StandardError.TextContent);
        Assert.Equal(baseline, governor.ReservedBytes);
        var smallValue = new byte[SmallValueBytes];
        for (var index = 0; index < Repetitions; index++)
        {
            Assert.Equal(0, await EchoAsync(smallValue));
            Assert.Equal(baseline, governor.ReservedBytes);
        }
        Assert.True(governor.PeakBytes >= baseline + SmallValueBytes + 1);

        async Task<int> EchoAsync(byte[] value)
        {
            var invocation = new CommandInvocation("echo", [ShellValue.FromBytes(value)], ShellPath.Root, [],
                FileDescriptor.StdIn, FileDescriptor.DevNull, FileDescriptor.StdErr);
            var result = await host.RunCommandAsync(invocation, CommandLaunchFailureReporting.Host, CancellationToken.None);
            return result.ShellExitCode;
        }
    }

    // Output bytes checked against Bash 5.2.21 with LC_ALL=C.UTF-8.

    [Theory]
    [InlineData(new[] { "FF", "C3", "A9" }, "FF20C320A90A")]
    [InlineData(new[] { "2D6E", "FF" }, "FF")]
    [InlineData(new[] { "2D6EFF" }, "2D6EFF0A")]
    [InlineData(new[] { "", "FF", "0D", "C3A9" }, "20FF200D20C3A90A")]
    public async Task HostedEcho_PreservesArgumentBytes(string[] argumentHex, string outputHex)
    {
        var host = new MockFileSystem();
        var arguments = argumentHex.Select(hex => ShellValue.FromBytes(Convert.FromHexString(hex))).ToArray();
        var invocation = new CommandInvocation("echo", arguments, currentDirectory: ShellPath.Root, [], null, null, null);
        var tool = Assert.IsType<Echo>(Echo.TryParse(invocation));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(Convert.FromHexString(outputHex), host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task HostedEcho_FormattingLimitUsesInvocationErrorDescriptor()
    {
        var host = new MockFileSystem();
        var opened = await host.OpenWritableFileAsync(new FilePathLookup(new ShellPath("/errors"), FileLinkFollowing.Follow), WritableFileOpenMode.WriteTruncate, FileCreationMode.OpenOrCreate, FileWriteRetention.AllowInMemory, CancellationToken.None);
        var descriptor = Assert.IsType<FileDescriptor>(opened.FileDescriptor);
        var invocation = new CommandInvocation("echo", [ShellValue.FromBytes(new byte[] { 0xff })],
            currentDirectory: ShellPath.Root, [], null, null, descriptor);
        Assert.True(invocation.TryChargeArgumentCopies(16 * 1024 * 1024 - 1, out _));
        var tool = Assert.IsType<Echo>(Echo.TryParse(invocation));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.True(invocation.ArgumentCopyLimitExceeded);
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        await host.CloseDescriptorAsync(descriptor);
        Assert.Equal("shell: word expansion exceeds its word or character limit\n", host.ReadFile("/errors"));
    }

    [Fact]
    public async Task HostedEcho_ChoosesFailureStatusForRejectedOutput()
    {
        var host = new MockFileSystem { FailOpenFileAppends = true };
        var opened = await host.OpenWritableFileAsync(new FilePathLookup(new ShellPath("/output"), FileLinkFollowing.Follow), WritableFileOpenMode.WriteTruncate, FileCreationMode.OpenOrCreate, FileWriteRetention.AllowInMemory, CancellationToken.None);
        var descriptor = Assert.IsType<FileDescriptor>(opened.FileDescriptor);
        var invocation = new CommandInvocation("echo", [ShellValue.FromBytes(new byte[] { 0xff })],
            currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: descriptor, stdErr: null);
        var tool = Assert.IsType<Echo>(Echo.TryParse(invocation));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal(1, host.AppendCallCount);
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task HostedEcho_DevNullDelegatesToHost()
    {
        var host = new MockFileSystem();
        var invocation = new CommandInvocation("echo", [ShellValue.FromBytes(new byte[] { 0xff })],
            currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: FileDescriptor.ForWritableDevNull(WritableFileOpenMode.WriteTruncate), stdErr: null);
        var tool = Assert.IsType<Echo>(Echo.TryParse(invocation));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(1, host.AppendCallCount);
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }
}
