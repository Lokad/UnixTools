using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tree;

namespace Lokad.UnixTools.Tests;

public partial class GrepTests
{
    [Fact]
    public async Task Grep_BatchesMissingCapturesAndKeepsFourOpensInFlight()
    {
        var host = new MockFileSystem { IncludeListingSnapshots = false, PreparedReadsAreBuffered = false };
        var paths = Enumerable.Range(0, 300).Select(index => $"/input/{index:D3}").ToArray();
        foreach (var path in paths)
            host.AddFile(path, "hit\n");
        var release = new TaskCompletionSource();
        var opened = 0;
        host.AfterReadOpen = _ =>
        {
            opened++;
            return release.Task;
        };
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "-r", "hit", "/input")));

        var search = tool.ExecuteAsync(host, CancellationToken.None);
        try
        {
            Assert.Equal(new[] { 1, 256 }, host.ResolutionBatches.Select(batch => batch.Count));
            Assert.Equal(4, opened);
        }
        finally
        {
            release.TrySetResult();
            await search;
        }

        Assert.Equal(0, await search);
        Assert.Equal(new[] { 1, 256, 44 }, host.ResolutionBatches.Select(batch => batch.Count));
        Assert.Equal(string.Concat(paths.Select(path => path + ":hit\n")), host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Grep_MixedCapturesKeepEarlierOutputAndSelectedVersions()
    {
        var files = new MockFileSystem { PreparedReadsAreBuffered = false };
        foreach (var name in new[] { "a", "b", "c", "d", "e", "f" })
            files.AddFile("/input/" + name, "hit\n");
        var listing = await files.ListDirectoryAsync(new FilePathLookup(new ShellPath("/input"), FileLinkFollowing.Follow),
            DirectoryMetadataRequest.None, DirectorySnapshotRequest.CaptureAvailable,
            DirectoryAccessPattern.SingleDirectory, CancellationToken.None);
        var host = new TestOperationVisitor([]) { FileHost = files, RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        host.EnqueueDirectoryEntries(listing.Entries.Select(entry => entry.Name is "b" or "d" or "f"
            ? entry with { Snapshot = null } : entry).ToArray());
        foreach (var _ in listing.Entries)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        files.AfterResolveFiles = () =>
        {
            if (files.ResolutionBatches.Count == 2)
            {
                Assert.Equal("/input/a:hit\n", Utf8Text.Decode(Assert.Single(host.Appends).Content));
                files.AddFile("/input/c", "replacement\n");
            }
        };
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "-r", "hit", "/input")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(new[] { "/input/b", "/input/d", "/input/f" }, host.ResolutionBatches[1].Select(path => path.Path));
        Assert.Equal(2, host.ResolutionBatches.Count);
        Assert.Equal(string.Concat(listing.Entries.Select(entry => "/input/" + entry.Name + ":hit\n")),
            string.Concat(host.Appends.Select(append => Utf8Text.Decode(append.Content))));
        Assert.Equal(0, files.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Grep_BatchedCaptureFailuresKeepDiagnosticsAndSiblings(bool silent)
    {
        var host = new MockFileSystem { IncludeListingSnapshots = false, PreparedReadsAreBuffered = false };
        foreach (var name in new[] { "first", "second", "third" })
            host.AddFile("/input/" + name, "hit\n");
        host.BeforeGetPathInfo = path =>
        {
            if (path.Path == "/input/second")
                throw new PermissionDeniedException("content denied\n");
        };
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", silent ? "-rs" : "-r", "hit", "/input")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(new[] { 1, 3 }, host.ResolutionBatches.Select(batch => batch.Count));
        Assert.Equal("/input/first:hit\n/input/third:hit\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(silent ? "" : "grep: /input/second: content denied\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Grep_OutputStopSkipsLaterCaptureBatches(bool failure)
    {
        var host = new MockFileSystem
        {
            IncludeListingSnapshots = false,
            PreparedReadsAreBuffered = false,
            AppendRemainsOpen = false,
            AppendError = failure ? new OperationError("output failed\n") : null
        };
        for (var index = 0; index < 300; index++)
            host.AddFile($"/input/{index:D3}", "hit\n");
        var opened = 0;
        host.AfterReadOpen = _ => { opened++; return Task.CompletedTask; };
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "-r", "hit", "/input")));

        Assert.Equal(failure ? 2 : 141, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(new[] { 1, 256 }, host.ResolutionBatches.Select(batch => batch.Count));
        Assert.Equal(4, opened);
        Assert.Equal(failure ? "" : "/input/000:hit\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-q")]
    [InlineData("-l")]
    [InlineData("-m1")]
    public async Task Grep_EarlyMatchModesDoNotBatchMissingCaptures(string option)
    {
        var host = new MockFileSystem { IncludeListingSnapshots = false, PreparedReadsAreBuffered = false };
        host.AddFile("/input/first", "hit\nhit\n");
        host.AddFile("/input/second", "hit\n");
        host.AfterReadOpen = path =>
        {
            if (path.Path == "/input/first")
                Assert.Equal(new[] { "/input", "/input/first" },
                    host.ResolutionBatches.Select(batch => Assert.Single(batch).Path));
            return Task.CompletedTask;
        };
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "-r", option, "hit", "/input")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.All(host.ResolutionBatches, batch => Assert.Single(batch));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Grep_SingleCaptureExceptionIsReportedWithoutRetry()
    {
        var host = new MockFileSystem { IncludeListingSnapshots = false };
        host.AddFile("/input/file", "hit\n");
        host.BeforeGetPathInfo = path =>
        {
            if (path.Path == "/input/file")
                throw new IOException("capture failed\n");
        };
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "-r", "hit", "/input")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(new[] { "/input", "/input/file" }, host.ResolutionBatches.Select(batch => Assert.Single(batch).Path));
        Assert.Equal("grep: /input/file: capture failed\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Grep_CancellationAfterBatchCaptureDoesNotOpenFiles()
    {
        using var cancellation = new CancellationTokenSource();
        var host = new MockFileSystem { IncludeListingSnapshots = false, PreparedReadsAreBuffered = false };
        host.AddFile("/input/first", "hit\n");
        host.AddFile("/input/second", "hit\n");
        host.AfterResolveFiles = () =>
        {
            if (host.ResolutionBatches.Count == 2)
                cancellation.Cancel();
        };
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "-r", "hit", "/input")));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, cancellation.Token));

        Assert.Equal(new[] { 1, 2 }, host.ResolutionBatches.Select(batch => batch.Count));
        Assert.Equal(0, host.ReadCallCount);
        Assert.Equal(0, host.OpenFileCount);
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }
}
