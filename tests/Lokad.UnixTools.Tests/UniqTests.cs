using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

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
        Assert.Equal(invalidSuffix ? 1 : 0,
            await Assert.IsAssignableFrom<IShellTool>(tool).ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Equal(invalidSuffix ? "" : "      2 a\n", fileSystem.GetOutput(FileDescriptor.StdOut));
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

        Assert.Equal("      2 a\n      1 b\n", fileSystem.GetOutput(FileDescriptor.StdOut));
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

    [Fact]
    public async Task NamedOutputReplacesOldContentAndPreservesRawRecords()
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = 1 };
        host.AddFile("/input", [0xff, 10, 0, 0xff, 10, 0, 65]);
        host.AddFile("/output", "old content");

        Assert.Equal(0, await RunAsync(host, "-zz", "--zero-terminated", "input", "output"));
        Assert.Equal(new byte[] { 0xff, 10, 0, 65, 0 }, host.ReadFileBytes("/output"));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-", true)]
    [InlineData("./-", false)]
    public async Task DashAndExplicitFileAreDistinctOutputs(string output, bool standard)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("x\nx\n");
        host.AddFile("/-", "old");

        Assert.Equal(0, await RunAsync(host, "-", output));
        Assert.Equal(standard ? "x\n" : "", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(standard ? "old" : "x\n", host.ReadFile("/-"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("missing", "out", "missing: No such file or directory")]
    [InlineData("file", "missing/out", "missing/out: No such file or directory")]
    [InlineData("file", "missing/../out", "missing/../out: No such file or directory")]
    public async Task FailedOpenLeavesExistingOutputIntact(string input, string output, string message)
    {
        var host = new MockFileSystem();
        host.AddFile("/file", "source");
        host.AddFile("/out", "old");

        Assert.Equal(1, await RunAsync(host, input, output));
        Assert.Equal("old", host.ReadFile("/out"));
        Assert.Equal("uniq: " + message + "\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, host.ReadCallCount);
    }

    [Fact]
    public async Task ExtraOperandRejectedBeforeOpeningOutput()
    {
        var host = new MockFileSystem();
        host.BeforeWritableOpen = _ => throw new InvalidOperationException("unexpected output");
        Assert.Equal(1, await RunAsync(host, "-", "out", "extra"));
        Assert.Contains("extra operand", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.ReadCallCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NamedOutputFailureReportsDestinationAndClosesBothDescriptors(bool writeFails)
    {
        var host = new MockFileSystem { FailOpenFileAppends = writeFails };
        host.AddFile("/input", "a\nb\n");
        FileDescriptor? destination = null;
        host.BeforeAppend = (descriptor, _, _) => destination ??= descriptor;
        host.AfterDescriptorClose = descriptor => descriptor == destination ? new OperationError("close failed\n") : null;

        Assert.Equal(1, await RunAsync(host, "input", "out"));
        Assert.Equal(writeFails ? "uniq: out: Write failed\n" : "uniq: out: close failed\n",
            host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    private static Task<int> RunAsync(MockFileSystem host, params string[] arguments) =>
        Assert.IsAssignableFrom<IShellTool>(Uniq.TryParse(BuildInvocation("uniq", arguments)))
            .ExecuteAsync(host, CancellationToken.None);

    private static CommandInvocation BuildInvocation(string command, params string[] arguments) =>
        new(command, arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root,
            [], stdIn: null, stdOut: null, stdErr: null);
}
