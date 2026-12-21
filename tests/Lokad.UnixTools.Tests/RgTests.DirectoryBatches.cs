using Lokad.UnixTools.Tools.Rg;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RgBatchesSiblingDirectoriesAndKeepsDepthFirstOrder(bool listFiles)
    {
        var host = new MockFileSystem();
        var expected = new List<string>();
        host.AddFile("/root/d00/a-nested/hit.txt", "match\n");
        expected.Add("/root/d00/a-nested/hit.txt");
        for (var i = 0; i < 70; i++)
        {
            var path = $"/root/d{i:00}/hit.txt";
            host.AddFile(path, "match\n");
            expected.Add(path);
        }
        host.AddFile("/root/.hidden/hit.txt", "match\n");
        host.AddFile("/root/d00/skip.log", "match\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-g", "*.txt", listFiles ? "--files" : "match", "/root")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(string.Concat(expected.Select(path => path + (listFiles ? "\n" : ":match\n"))), host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(new[] { 32, 32, 6 }, host.DirectoryListingBatches.Where(batch => batch.Count > 1).Select(batch => batch.Count));
        Assert.DoesNotContain(host.DirectoryListingBatches.SelectMany(batch => batch), path => path.Path.Contains(".hidden"));
        Assert.All(host.DirectorySnapshotRequests, request => Assert.Equal(
            listFiles ? DirectorySnapshotRequest.None : DirectorySnapshotRequest.CaptureAvailable, request));
        if (listFiles)
            Assert.Empty(host.ResolutionBatches);
        else
            Assert.Equal("/root", Assert.Single(Assert.Single(host.ResolutionBatches)).Path);
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task RgKeepsFourLoadsInFlightAcrossAlreadyListedSiblings(int filesPerDirectory)
    {
        var host = new MockFileSystem { PreparedReadsAreBuffered = false };
        for (var directory = 0; directory < 4; directory++)
            for (var file = 0; file < filesPerDirectory; file++)
                host.AddFile($"/root/d{directory}/{file}", "hit\n");
        var release = new TaskCompletionSource();
        var opened = 0;
        host.AfterReadOpen = _ =>
        {
            opened++;
            return release.Task;
        };
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "absent", "/root")));

        var search = tool.ExecuteAsync(host, CancellationToken.None);
        try
        {
            Assert.Equal(new[] { 1, 4 }, host.DirectoryListingBatches.Select(batch => batch.Count));
            Assert.Equal(4, opened);
        }
        finally
        {
            release.TrySetResult();
            await search;
        }
        Assert.Equal(1, await search);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task RgDrainsEarlierSiblingsBeforeReportingCachedListingFailure(bool quiet, bool closeOutput)
    {
        var host = new MockFileSystem { AppendRemainsOpen = !closeOutput };
        host.AddFile("/root/first/hit", "match\n");
        host.AddDirectory("/root/second");
        host.BeforeListDirectory = path =>
        {
            if (path.Path == "/root/second")
                host.AddFile(path.Path, "replacement");
        };
        host.BeforeAppend = (descriptor, _, _) =>
        {
            if (descriptor == FileDescriptor.StdErr)
                Assert.Equal("/root/first/hit:match\n", host.GetOutput(FileDescriptor.StdOut));
        };
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", quiet ? ["-q", "match", "/root"] : ["match", "/root"])));

        Assert.Equal(quiet || closeOutput ? 0 : 2, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(new[] { 1, 2 }, host.DirectoryListingBatches.Select(batch => batch.Count));
        Assert.Equal(quiet ? "" : "/root/first/hit:match\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(quiet || closeOutput ? "" : "rg: /root/second: Not a directory\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task RgStopsBeforeTheNextDirectoryBatchAndDoesNotReportUnvisitedFailures()
    {
        var host = new MockFileSystem();
        for (var i = 0; i < SearchTestTools.FileLimit + 1; i++)
            host.AddFile($"/root/d00/{i}.txt", "match\n");
        for (var i = 1; i < 70; i++)
            host.AddDirectory($"/root/d{i:00}");
        host.BeforeListDirectory = path =>
        {
            if (path.Path == "/root/d01")
                host.AddFile(path.Path, "replacement");
        };
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "match", "/root")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(new[] { 1, 32 }, host.DirectoryListingBatches.Select(batch => batch.Count));
        Assert.Equal($"rg: this search would open and read over {SearchTestTools.FileLimit} files\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(SearchTestTools.FileLimit, host.GetOutput(FileDescriptor.StdOut).Count(value => value == '\n'));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task RgReportsBatchedDirectoryFailuresAtTheirTraversalPosition()
    {
        var host = new MockFileSystem();
        host.AddDirectory("/root/first/nested");
        host.AddDirectory("/root/second");
        host.AddFile("/root/third/hit", "match\n");
        host.BeforeListDirectory = path =>
        {
            if (path.Path is "/root/first/nested" or "/root/second")
                host.AddFile(path.Path, "replacement");
        };
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "match", "/root")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("rg: /root/first/nested: Not a directory\nrg: /root/second: Not a directory\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("/root/third/hit:match\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Contains(host.DirectoryListingBatches, batch => batch.Count == 3);
    }
}
