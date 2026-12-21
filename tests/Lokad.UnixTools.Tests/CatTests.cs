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

public sealed class CatTests
{
    [Fact]
    public async Task Cat_PrintsFileContents()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "hello\nworld\n");

        var tool = Assert.IsType<Cat>(Cat.TryParse(BuildInvocation("cat", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("hello\nworld\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-nn --number", "     1\tab\n     2\t\n     3\tz")]
    [InlineData("-nb", "     1\tab\n\n     2\tz")]
    [InlineData("--number-nonblank -n", "     1\tab\n\n     2\tz")]
    [InlineData("--show-ends -E", "ab$\n$\nz")]
    public async Task FormattingTreatsAdjacentOperandsAsOneStream(string flags, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "a");
        host.AddFile("/b", "b\n\nz");
        var tool = Assert.IsType<Cat>(Cat.TryParse(BuildInvocation("cat", [..flags.Split(' '), "a", "b"])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-A --show-all")]
    [InlineData("--show-tabs --show-ends --show-nonprinting")]
    [InlineData("-te")]
    [InlineData("-vet")]
    public async Task VisibleBytesPreserveHighBitAndControlDistinctions(string flags)
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes([9, 127, 128, 137, 255, 13, 10, 0]);
        var tool = Assert.IsType<Cat>(Cat.TryParse(BuildInvocation("cat", flags.Split(' '))));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("^I^?M-^@M-^IM-^?^M$\n^@", host.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task CrLfSplitAcrossReadAndOperandBoundariesLeavesFinalCrUntouched()
    {
        var host = new MockFileSystem();
        var prefix = new string('x', 64 * 1024 - 1);
        host.AddFile("/first", prefix + "\r\nend\r");
        host.AddFile("/second", "\n\r");
        var tool = Assert.IsType<Cat>(Cat.TryParse(BuildInvocation("cat", "-E", "first", "second")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(prefix + "^M$\nend^M$\n\r", host.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public void NumberingExpandsBeyondInt32()
    {
        Span<byte> buffer = stackalloc byte[24];
        var length = Cat.WriteNumber((long)int.MaxValue + 1, buffer);
        Assert.True(buffer[..length].SequenceEqual("2147483648\t"u8));
    }

    [Fact]
    public async Task SqueezeUsesPhysicalLinesAcrossBoundariesAndRespectsEndOfOptions()
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "first");
        host.AddFile("/--number", "\n\n\nlast");
        var tool = Assert.IsType<Cat>(Cat.TryParse(BuildInvocation(
            "cat", "-ss", "--squeeze-blank", "a", "--", "--number")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("first\n\nlast", host.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task NumberingLargeUnterminatedInputUsesFixedBuffers()
    {
        var memory = new Hosting.Memory.MemoryGovernor(128 * 1024);
        var host = new MockFileSystem { MemoryBudget = memory };
        var line = new string('x', 1024 * 1024);
        host.AddFile("/long", line);
        var tool = Assert.IsType<Cat>(Cat.TryParse(BuildInvocation("cat", "-nE", "long")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("     1\t" + line, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, memory.ReservedBytes);
    }

    [Fact]
    public async Task Cat_PreservesAnUnterminatedFinalLine()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "value");

        var tool = Assert.IsType<Cat>(Cat.TryParse(BuildInvocation("cat", "/file.txt")));
        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));

        Assert.Equal("value", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Cat_ResolvesRelativePathsUsingWorkingDirectory()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/work/data.txt", "hello\n");

        var currentDirectory = new ShellPath("/work");
        var tool = Assert.IsType<Cat>(Cat.TryParse(BuildInvocation("cat", currentDirectory, "data.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("hello\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Cat_PropagatesTerminalCloseFailure()
    {
        var host = new TestOperationVisitor([]);
        host.EnqueueOpenFileDescriptor(9);
        host.EnqueueReadResult(ReadResult.Success("value\n"u8.ToArray(), [], reachedEoF: true));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueCloseDescriptorException(new IOException("close failed"));
        host.EnqueueCloseDescriptor();
        var tool = Assert.IsType<Cat>(Cat.TryParse(BuildInvocation("cat", "/file.txt")));

        await Assert.ThrowsAsync<IOException>(() => tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal([new FileDescriptor(9)], host.ClosedDescriptors);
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

    private static CommandInvocation BuildInvocation(
        string command,
        ShellPath currentDirectory,
        params string[] arguments)
    {
        var argumentBytes = new List<string>(arguments.Length);
        for (var index = 0; index < arguments.Length; index++)
        {
            argumentBytes.Add(arguments[index]);
        }

        return new CommandInvocation(command, argumentBytes.Select(ShellValue.FromText).ToArray(), currentDirectory, [], stdIn: null, stdOut: null, stdErr: null);
    }

    /// <summary>
    /// Passes through a string value for test inputs.
    /// </summary>
    private static string Utf8(string value) => value;
}
