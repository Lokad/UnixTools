using Lokad.ContentAddr;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools.Rg;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Rg_EmitsEarlierFilesBeforeListingAnotherDirectory(bool listFiles, bool snapshots)
    {
        var host = new MockFileSystem { IncludeListingSnapshots = snapshots };
        host.AddFile("/root/first", "hit\n");
        host.AddFile("/root/later/last", "hit\n");
        var suffix = listFiles ? "\n" : ":hit\n";
        host.BeforeListDirectory = path =>
        {
            if (path.Path == "/root/later")
                Assert.Equal("/root/first" + suffix, host.GetOutput(FileDescriptor.StdOut));
        };
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", listFiles ? "--files" : "hit", "/root")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("/root/first" + suffix + "/root/later/last" + suffix, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Rg_EarlyCompletionSkipsLaterDirectoryRequests(bool quiet, bool writeFailure)
    {
        var host = new MockFileSystem
        {
            AppendRemainsOpen = quiet,
            AppendError = writeFailure ? new OperationError("output failed\n") : null
        };
        host.AddFile("/root/first", "hit\n");
        host.AddFile("/root/later/last", "hit\n");
        host.BeforeListDirectory = path =>
        {
            if (path.Path == "/root/later")
                throw new IOException("unselected directory");
        };
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", quiet ? ["-q", "hit", "/root"] : ["hit", "/root"])));

        Assert.Equal(writeFailure ? 2 : 0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("/root", Assert.Single(Assert.Single(host.DirectoryListingBatches)).Path);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Rg_SearchesEachResolutionBatchBeforeRequestingTheNext(bool explicitPaths, bool quiet)
    {
        var host = new MockFileSystem { IncludeListingSnapshots = false };
        var paths = Enumerable.Range(0, 300).Select(index => $"/input/{index:D3}").ToArray();
        foreach (var path in paths)
            host.AddFile(path, "hit\n");
        var failure = new IOException("later resolution failed");
        host.AfterResolveFiles = () =>
        {
            if (host.ResolutionBatches.Count == (explicitPaths ? 2 : 3))
            {
                Assert.Equal(string.Concat(paths.Take(256).Select(path => path + ":hit\n")), host.GetOutput(FileDescriptor.StdOut));
                throw failure;
            }
        };
        string[] arguments = [.. quiet ? new[] { "-q" } : [], "hit", .. explicitPaths ? paths : ["/input"]];
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", arguments)));

        if (quiet)
        {
            Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
            Assert.Equal(explicitPaths ? 1 : 2, host.ResolutionBatches.Count);
            Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        }
        else
            Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => tool.ExecuteAsync(host, CancellationToken.None)));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rg_QuietMatchOverridesDiscoveryErrorsAndSkipsLaterDirectories(bool silent)
    {
        var host = new MockFileSystem();
        host.AddFile("/hit", "hit\n");
        host.AddFile("/later/file", "hit\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            ["-q", "-F", "--sort=path", .. silent ? new[] { "--no-messages" } : [], "hit", "/missing", "/hit", "/later"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Empty(host.DirectoryListingBatches);
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(silent ? "" : "rg: /missing: No such file or directory\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(true, "hit")]
    [InlineData(false, "miss")]
    public async Task Rg_QuietSearchRetainsDiagnosticFailureOrUnresolvedInputError(bool failWrite, string pattern)
    {
        var files = new MockFileSystem();
        files.AddFile("/input", "hit\n");
        var host = new TestOperationVisitor([]) { FileHost = files, RecordAppends = true };
        host.EnqueueAppendResult(failWrite
            ? DescriptorWriteResult.Failure(new OperationError("write failed\n"))
            : DescriptorWriteResult.Open);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-q", "-F", pattern, "/missing", "/input")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(FileDescriptor.StdErr, Assert.Single(host.Appends).Descriptor);
        Assert.Equal(0, files.OpenFileCount);
    }

    [Fact]
    public async Task Rg_EmitsCapturedPrefixAndBatchesMixedUncapturedFiles()
    {
        var fileHost = new MockFileSystem();
        foreach (var name in new[] { "a", "b", "c", "d" })
            fileHost.AddFile("/root/" + name, "hit\n");
        var path = new FilePathLookup(new ShellPath("/root"), FileLinkFollowing.Follow);
        var listing = await fileHost.ListDirectoryAsync(path, DirectoryMetadataRequest.None,
            DirectorySnapshotRequest.CaptureAvailable, DirectoryAccessPattern.SingleDirectory, CancellationToken.None);
        var host = new TestOperationVisitor([]) { FileHost = fileHost, RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        host.EnqueueDirectoryEntries(listing.Entries.Select(entry => entry.Name is "b" or "d"
            ? entry with { Snapshot = null } : entry).ToArray());
        foreach (var _ in listing.Entries)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        fileHost.AfterResolveFiles = () =>
        {
            if (fileHost.ResolutionBatches.Count == 2)
                Assert.Equal("/root/a:hit\n", Utf8Text.Decode(Assert.Single(host.Appends).Content));
        };
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "hit", "/root")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(new[] { 1, 2 }, host.ResolutionBatches.Select(batch => batch.Count));
        Assert.Equal("/root/a:hit\n/root/b:hit\n/root/c:hit\n/root/d:hit\n",
            string.Concat(host.Appends.Select(append => Utf8Text.Decode(append.Content))));
        Assert.Equal(0, fileHost.OpenFileCount);
    }

    [Fact]
    public async Task Rg_IncrementalGroupsKeepStdinPositionWithoutCumulativeSizeLimit()
    {
        var store = new MemoryStore();
        var blob = new ObservedBlob(store[(await store.WriteAsync("hit\n"u8.ToArray(), CancellationToken.None)).Hash], false);
        await using var host = new RgTestHost(TreeSource.Source(Enumerable.Range(0, 5)
            .Select(index => TreeSource.BlobFile($"{index}", 110L * 1024 * 1024, blob)).ToArray()));
        host.Host.SetStandardInput("hit stdin\n"u8.ToArray());
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "hit", "/0", "/1", "/2", "/3", "-", "/4")));

        Assert.Equal(0, await tool.ExecuteAsync(host.Host, CancellationToken.None));

        Assert.Equal("/0:hit\n/1:hit\n/2:hit\n/3:hit\n<stdin>:hit stdin\n/4:hit\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(5, blob.OpenCount);
    }

    [Fact]
    public async Task Rg_CancellationDuringLaterDiscoveryKeepsEarlierOutputAndClosesFiles()
    {
        using var cancellation = new CancellationTokenSource();
        var host = new MockFileSystem { PreparedReadsAreBuffered = false };
        host.AddFile("/root/first", "hit\n");
        host.AddFile("/root/later/last", "hit\n");
        host.BeforeListDirectory = path =>
        {
            if (path.Path == "/root/later")
            {
                cancellation.Cancel();
                cancellation.Token.ThrowIfCancellationRequested();
            }
        };
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "hit", "/root")));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, cancellation.Token));

        Assert.Equal("/root/first:hit\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }
}
