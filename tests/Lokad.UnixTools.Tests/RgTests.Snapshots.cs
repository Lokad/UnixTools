using Lokad.UnixTools.Tools.Rg;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RgReusesListingSnapshotsAndBatchesRemainingCandidates(bool snapshots)
    {
        var host = new MockFileSystem { IncludeListingSnapshots = snapshots };
        for (var i = 0; i < 300; i++)
            host.AddFile($"/input/{i}.txt", "match\n");
        host.AddFile("/input/skipped.log", "match\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-g", "*.txt", "match", "/input")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(300, host.GetOutput(FileDescriptor.StdOut).Count(value => value == '\n'));
        Assert.Equal(DirectorySnapshotRequest.CaptureAvailable, Assert.Single(host.DirectorySnapshotRequests));
        Assert.Equal("/input", Assert.Single(host.ResolutionBatches[0]).Path);
        Assert.Equal(snapshots ? new[] { 1 } : [1, 256, 44], host.ResolutionBatches.Select(batch => batch.Count));
        if (!snapshots)
        {
            Assert.DoesNotContain(host.ResolutionBatches.SelectMany(batch => batch), path => path.Path.EndsWith("skipped.log"));
        }
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task RgListsFilesWithASizeFilterUsingAvailableSnapshots()
    {
        var host = new MockFileSystem();
        host.AddFile("/input/small", "x");
        host.AddFile("/input/large", "large");
        host.AddFile("/input/nested/small", "y");
        host.AddFile("/input/nested/large", "large");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--files", "--max-filesize", "1", "/input")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("/input/nested/small\n/input/small\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(new[] { DirectorySnapshotRequest.CaptureAvailable, DirectorySnapshotRequest.CaptureAvailable },
            host.DirectorySnapshotRequests);
        Assert.Empty(host.ResolutionBatches);
        Assert.Equal("/input", Assert.Single(Assert.Single(host.PathInfoBatches).Paths).Path);
        Assert.Equal(0, host.ReadCallCount);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task RgResolvesExplicitPathsTogether()
    {
        var host = new MockFileSystem();
        host.AddFile("/one", "match\n");
        host.AddFile("/two", "match\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "match", "/one", "/two")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(new[] { "/one", "/two" }, Assert.Single(host.ResolutionBatches).Select(path => path.Path));
        Assert.Empty(host.PathInfoBatches);
        Assert.Equal("/one:match\n/two:match\n", host.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task RgPreservesSnapshotCaptureFailureWithoutResolvingThePathAgain()
    {
        var error = new OperationError("content denied\n") { Kind = OperationErrorKind.PermissionDenied };
        var resolution = FilePathResolutionResult.Success(FilePathInfo.FromKind(FilePathKind.File)) with
        {
            File = FileSnapshotResult.Failure(error)
        };
        var host = new TestOperationVisitor([]) { PathResolutions = [resolution], RecordAppends = true };
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "match", "/input")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("/input", Assert.Single(Assert.Single(host.ResolutionBatches)).Path);
        Assert.Equal("rg: /input: content denied\n", Utf8Text.Decode(Assert.Single(host.Appends).Content));
    }
}
