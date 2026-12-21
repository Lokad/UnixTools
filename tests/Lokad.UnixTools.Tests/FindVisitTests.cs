using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class FindVisitTests
{
    [Theory]
    [InlineData("a\n", "a", "-print")]
    [InlineData("./a\0", ".", "-path", "./a", "-print0")]
    [InlineData("./a\n", "-path", "*/a")]
    [InlineData("./.dot\n", ".", "-name", "*dot")]
    [InlineData("d/../a\n", "d/../a", "-ipath", "D/../A")]
    public async Task PredicatesAndOutputKeepOperandSpelling(string expected, params string[] arguments)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "data");
        host.AddFile("/.dot", "");
        host.AddDirectory("/d");
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", arguments)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-empty")]
    [InlineData("-empty", "-o", "-empty")]
    [InlineData("-empty", "-o", "-type", "d")]
    public async Task PredicatesAndTraversalShareOneListing(params string[] expression)
    {
        var host = new MockFileSystem();
        host.AddFile("/dir/child", "content");
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", ["/dir", .. expression])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Single(host.DirectoryListingBatches);
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task ExecInvalidatesTheProbeBeforeDescending()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        host.EnqueueDirectoryEntries([]);
        host.EnqueueCommandExitCode(0);
        host.EnqueueDirectoryEntries([new DirectoryEntry("created", FilePathKind.File)]);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find",
            "/dir", "-type", "d", "-empty", "-exec", "create", "{}", ";", "-o", "-print")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(2, host.DirectoryListingRequests.Count);
        Assert.Equal(["create"], host.CommandNames);
        Assert.Equal("/dir/created\n"u8.ToArray(), Assert.Single(host.Appends).Content);
    }

    [Fact]
    public async Task PostorderEmptyChecksSeeTheEffectsOfDeletingChildren()
    {
        var host = new MockFileSystem();
        host.AddFile("/dir/child", "");
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "/dir", "-empty", "-delete", "-print")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("/dir/child\n/dir\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(2, host.DirectoryListingBatches.Count);
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task BelowMinimumDepthNeverEvaluatesMetadataPredicates()
    {
        var host = new TestOperationVisitor([]);
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find",
            "/dir", "-mindepth", "1", "-maxdepth", "0", "-empty")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.DirectoryListingRequests);
    }
}
