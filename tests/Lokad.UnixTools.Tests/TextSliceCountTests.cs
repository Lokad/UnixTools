using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed class TextSliceCountTests
{
    [Theory]
    [InlineData("two\n", "+2")]
    [InlineData("two\n", "+2l", "-")]
    [InlineData("ne\ntwo\n", "+2c", "a")]
    [InlineData("two\n", "+2", "--", "a")]
    [InlineData("one\ntwo\n", "+0", "a")]
    [InlineData("literal\n", "--", "+2")]
    [InlineData("literal\n", "+1", "+2")]
    [InlineData("==> a <==\none\ntwo\n\n==> +2 <==\nliteral\n", "a", "+2")]
    [InlineData("==> +2 <==\nliteral\n\n==> a <==\none\ntwo\n\n==> b <==\nlast\n", "+2", "a", "b")]
    [InlineData("==> +2k <==\nother\n\n==> a <==\none\ntwo\n", "+2k", "a")]
    public async Task TailRecognizesCompactStartsOnlyInTheHistoricalPosition(string expected, params string[] arguments)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("one\ntwo\n");
        host.AddFile("/a", "one\ntwo\n");
        host.AddFile("/b", "last\n");
        host.AddFile("/+2", "literal\n");
        host.AddFile("/+2k", "other\n");

        Assert.Equal(0, await Parse("tail", arguments).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task TailCompactBlockStartIsOneBased()
    {
        var host = new MockFileSystem();
        host.SetStandardInput(new string('x', 511) + "keep");
        Assert.Equal(0, await Parse("tail", "+1b").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("keep", host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("head", 6, 2)]
    [InlineData("tail", 6, 2)]
    [InlineData("head", 7, 0)]
    [InlineData("tail", 7, 0)]
    public async Task CompactCountsChargeReconstruction(string command, int availableCharacters, int expectedExitCode)
    {
        var invocation = new CommandInvocation(command, [ShellValue.FromText("-0007")], currentDirectory: ShellPath.Root, [], null, null, null);
        // Decoding "007" costs three characters; reconstructing "0007" costs four more.
        Assert.True(invocation.TryChargeArgumentCopies(16 * 1024 * 1024 - availableCharacters, out _));
        var host = new MockFileSystem();
        host.SetStandardInput("line\n");
        var tool = Assert.IsAssignableFrom<IShellTool>(Head.TryParse(invocation) ?? Tail.TryParse(invocation));

        Assert.Equal(expectedExitCode, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expectedExitCode == 0 ? "line\n" : "", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(expectedExitCode == 0 ? "" : "shell: word expansion exceeds its word or character limit\n",
            host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(expectedExitCode != 0, invocation.ArgumentCopyLimitExceeded);
    }

    [Theory]
    [InlineData("head", "-c1K", 1024)]
    [InlineData("head", "-c1kB", 1000)]
    [InlineData("head", "--bytes=1b", 512)]
    [InlineData("tail", "-c1KiB", 1024)]
    [InlineData("tail", "--bytes=KB", 1000)]
    public async Task ByteSuffixesUseTheDeclaredScale(string command, string count, int length)
    {
        var host = new MockFileSystem();
        var input = new byte[1100];
        input[0] = 0xff;
        input[^1] = 0xfe;
        host.SetStandardInputBytes(input);
        Assert.Equal(0, await Parse(command, count).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(command == "head" ? input[..length] : input[^length..], host.GetOutputBytes(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData(false, 65535)]
    [InlineData(false, 65536)]
    [InlineData(true, 65537)]
    public async Task NullRecordsAndFinalFragmentsSurviveBlockBoundaries(bool terminated, int length)
    {
        var first = Enumerable.Repeat((byte)0xff, length).Append((byte)0).ToArray();
        var second = Enumerable.Repeat((byte)'\n', 131_073).Append((byte)0).ToArray();
        byte[] third = terminated ? [0xfe, 0] : [0xfe];
        var input = first.Concat(second).Concat(third).ToArray();
        foreach (var (command, count, expected) in new[]
        {
            ("head", "-n1", first), ("tail", "-n1", third),
            ("head", "-n-2", first), ("tail", "-n+2", second.Concat(third).ToArray()),
            ("head", "-c-65537", input[..^65537]), ("tail", "-c65537", input[^65537..])
        })
        {
            var host = new MockFileSystem();
            host.SetStandardInputBytes(input);
            Assert.Equal(0, await Parse(command, "-zz", "--zero-terminated", count, "-").ExecuteAsync(host, CancellationToken.None));
            Assert.Equal(expected, host.GetOutputBytes(FileDescriptor.StdOut));
        }
    }

    [Fact]
    public async Task KnownSizeByteOmissionReadsOnlyThePrefix()
    {
        var budget = new MemoryGovernor(3);
        var host = new MockFileSystem { MemoryBudget = budget };
        host.AddFile("/input", new byte[3 + 1024 * 1024]);
        Assert.Equal(0, await Parse("head", "-c-1M", "/input").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(3, host.GetOutputBytes(FileDescriptor.StdOut).Length);
        Assert.Equal(0, budget.ReservedBytes);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task UndecidedSuffixCannotExceedTheSessionBudget()
    {
        var budget = new MemoryGovernor(256 * 1024);
        var host = new MockFileSystem { MemoryBudget = budget };
        host.AddFile("/input", new byte[1024 * 1024]);
        Assert.Equal(1, await Parse("head", "-n-1", "/input").ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal("head: shared memory budget exhausted\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, budget.ReservedBytes);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task NegativeHeadStopsWhenTheConsumerCloses()
    {
        var host = new MockFileSystem { AppendRemainsOpen = false };
        host.SetStandardInputBytes(new byte[1024 * 1024]);
        Assert.Equal(0, await Parse("head", "-c-1").ExecuteAsync(host, CancellationToken.None));
        Assert.InRange(host.ReadCallCount, 1, 3);
    }

    private static IShellTool Parse(string command, params string[] args)
    {
        var invocation = new CommandInvocation(command, args.Select(ShellValue.FromText).ToArray(),
            ShellPath.Root, [], null, null, null);
        return Assert.IsAssignableFrom<IShellTool>(Head.TryParse(invocation) ?? Tail.TryParse(invocation));
    }
}
