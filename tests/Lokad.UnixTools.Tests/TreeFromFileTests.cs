using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Memory;
using ShellTreeTool = Lokad.UnixTools.Tools.Tree;

namespace Lokad.UnixTools.Tests;

public sealed class TreeFromFileTests
{
    [Theory]
    [InlineData("-P a/*.txt", ".\na\none.txt\n")]
    [InlineData("-I a/tmp", ".\na\none.txt\nx.bin\nb\ntwo.txt\n")]
    [InlineData("--matchdirs -P a/tmp", ".\na\ntmp\nkeep\nskip\n")]
    [InlineData("-f -P a/*.txt", ".\n./a\n./a/one.txt\n")]
    public async Task SlashPatternsUseTheWholeNormalizedPrefixAcrossSharedBranches(string flags, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("a/one.txt\na/x.bin\na/tmp/skip\na/tmp/keep\nb/two.txt\n");
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(
            BuildInvocation("tree", ["--fromfile", "-i", "--noreport", "--prune", .. flags.Split(' ')])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task DeepSlashFilteringRetainsComponentsWithinLinearBudget()
    {
        var governor = new MemoryGovernor(3 * 1024 * 1024);
        var host = new MockFileSystem { MemoryBudget = governor };
        var parts = Enumerable.Repeat("abcdefghijklmnop", 2048).Append("leaf");
        host.SetStandardInput(string.Join('/', parts) + "\n");
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(
            BuildInvocation("tree", "--fromfile", "-i", "--noreport", "-I", "none/*")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(".\n" + string.Join('\n', parts) + "\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Fact]
    public async Task CancellingFilteredListsReleasesScratchAndClosesInput()
    {
        var governor = new MemoryGovernor(1024 * 1024);
        using var cancel = new CancellationTokenSource();
        var host = new MockFileSystem { MemoryBudget = governor, BeforeRead = cancel.Cancel };
        host.AddFile("/list", "a/b\n");
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(
            BuildInvocation("tree", "--fromfile", "-I", "none/*", "list")));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, cancel.Token));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Theory]
    [InlineData("-U", "b\na\nz\n")]
    [InlineData("-UrU", "b\na\nz\n")]
    [InlineData("-r --sort=none", "b\na\nz\n")]
    [InlineData("--sort=name -U", "b\na\nz\n")]
    [InlineData("-U --sort=name", "a\nb\nz\n")]
    [InlineData("-tU", "b\na\nz\n")]
    [InlineData("-Ut", "a\nb\nz\n")]
    public async Task UnsortedKeepsListingOrderUntilAnotherSortIsSelected(string options, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("b\na\nz\n");
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(
            BuildInvocation("tree", ["--fromfile", "-i", "--noreport", .. options.Split(' ')])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(".\n" + expected, host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-if --prune -P *.txt", ".\n./a\n./a/file.txt\n./b\n./b/file.txt\n\n3 directories, 2 files\n")]
    [InlineData("-iF --sort=none", "./\nb/\nfile.txt\na/\nfile.txt\nz\nempty/\nsub/\na\nabs/\npath\nspace here\n\n6 directories, 6 files\n")]
    [InlineData("-idF", ".\na\nabs\nb\nempty\nsub\n\n6 directories\n")]
    [InlineData("-iF -a", "./\n../\nout\n.hid\na/\nfile.txt\nabs/\npath\nb/\nfile.txt\nempty/\nspace here\nsub/\na\nz\n\n7 directories, 8 files\n")]
    [InlineData("-iF -L1", "./\na/\nabs/\nb/\nempty/\nspace here\nsub/\nz\n\n6 directories, 2 files\n")]
    public async Task PathListsDoNotResolveTheirEntries(string options, string output)
    {
        var governor = new MemoryGovernor(1024 * 1024);
        var host = new MockFileSystem { MaximumReadWindowBytes = 2, MemoryBudget = governor };
        host.SetStandardInput("b/file.txt\na/file.txt\nz\nb/file.txt\nempty/\n.hid\n./sub/a\n/abs/path\n../out\nspace here");
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(
            BuildInvocation("tree", ["--fromfile", "--fromfile", .. options.Split(' ')])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Empty(host.PathInfoBatches);
        Assert.Empty(host.DirectoryMetadataRequests);
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Fact]
    public async Task NamedListIsReadAndClosedBeforeReportCreation()
    {
        var host = new MockFileSystem();
        host.AddFile("/list", "d/f\n");
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(
            BuildInvocation("tree", "--fromfile", "-iJ", "-o", "out", "list")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("[{\"type\":\"file\",\"name\":\"list\",\"contents\":[{\"type\":\"directory\",\"name\":\"d\",\"contents\":[{\"type\":\"file\",\"name\":\"f\"}]}]},{\"type\":\"report\",\"directories\":2,\"files\":1}]\n",
            host.ReadFile("/out"));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Empty(host.DirectoryMetadataRequests);
    }

    [Fact]
    public async Task ListEscapesControlsAndMalformedBytes()
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes([.. "a\tx\r\nb"u8, 0xff, (byte)'\n']);
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(
            BuildInvocation("tree", "--fromfile", "-i", "--noreport")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(".\na\\011x\nb\\377\n", host.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task RefusedRetentionClosesTheInputAndPreservesTheReport()
    {
        var governor = new MemoryGovernor(65536);
        var host = new MockFileSystem { MemoryBudget = governor };
        host.AddFile("/list", string.Join('\n', Enumerable.Range(1, 2000)));
        host.AddFile("/out", "keep");
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(
            BuildInvocation("tree", "--fromfile", "-o", "out", "list")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("memory budget", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("keep", host.ReadFile("/out"));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, governor.ReservedBytes);
    }
}
