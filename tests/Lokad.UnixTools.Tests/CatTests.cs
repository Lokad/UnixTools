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

    [Fact]
    public async Task Cat_NumberLines()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\nb\n");

        var tool = Assert.IsType<Cat>(Cat.TryParse(BuildInvocation("cat", "-n", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("1\ta\n2\tb\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Cat_NumberNonBlank()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\n\nb\n");

        var tool = Assert.IsType<Cat>(Cat.TryParse(BuildInvocation("cat", "-b", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("1\ta\n\n2\tb\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Cat_SqueezesBlankLines()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\n\n\nb\n");

        var tool = Assert.IsType<Cat>(Cat.TryParse(BuildInvocation("cat", "-s", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("a\n\nb\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Cat_ShowsNonPrinting()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\tb\n");

        var tool = Assert.IsType<Cat>(Cat.TryParse(BuildInvocation("cat", "-A", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("a^Ib$\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Cat_GroupedVisibleOptionsAreAccepted()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\tb\n");

        var tool = Assert.IsType<Cat>(Cat.TryParse(BuildInvocation("cat", "-te", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("a^Ib$\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Cat_GroupedVisibleOptionsWithVAreAccepted()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\tb\n");

        var tool = Assert.IsType<Cat>(Cat.TryParse(BuildInvocation("cat", "-vet", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("a^Ib$\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Cat_PreservesAnUnterminatedFinalLine()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "value");

        var tool = Assert.IsType<Cat>(Cat.TryParse(BuildInvocation("cat", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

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
