using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed class UniqTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Uniq_LongRepeatedFlagGroupHasBoundedAllocations(bool invalidSuffix)
    {
        Uniq.TryParse(BuildInvocation("uniq", "-c"));
        var flags = "-" + new string('c', 32 * 1024) + (invalidSuffix ? "x" : "");
        var invocation = BuildInvocation("uniq", flags, "/file.txt");

        var before = GC.GetAllocatedBytesForCurrentThread();
        var tool = Uniq.TryParse(invocation);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // Keep allocations proportional to the group size, including errors.
        Assert.InRange(allocated, 0, 512 * 1024);
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\na\n");
        Assert.Equal(invalidSuffix ? 2 : 0,
            await Assert.IsAssignableFrom<IShellTool>(tool).ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Equal(invalidSuffix ? "" : "2 a\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(invalidSuffix ? "uniq: invalid option -- -x\n" : "", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Uniq_RemovesDuplicates()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\na\nb\n");

        var tool = Assert.IsType<Uniq>(Uniq.TryParse(BuildInvocation("uniq", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("a\nb\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Uniq_CountsDuplicates()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\na\nb\n");

        var tool = Assert.IsType<Uniq>(Uniq.TryParse(BuildInvocation("uniq", "-c", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("2 a\n1 b\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Uniq_OnlyDuplicates()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\na\nb\n");

        var tool = Assert.IsType<Uniq>(Uniq.TryParse(BuildInvocation("uniq", "-d", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("a\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Uniq_OnlyUnique()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\na\nb\n");

        var tool = Assert.IsType<Uniq>(Uniq.TryParse(BuildInvocation("uniq", "-u", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("b\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Uniq_IgnoreCase()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "A\na\n");

        var tool = Assert.IsType<Uniq>(Uniq.TryParse(BuildInvocation("uniq", "-i", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("A\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Uniq_TerminatesAnUnterminatedInputRecord()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "value");

        var tool = Assert.IsType<Uniq>(Uniq.TryParse(BuildInvocation("uniq", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("value\n", fileSystem.GetOutput(FileDescriptor.StdOut));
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
