using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public partial class GrepTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Grep_ReusesListingSnapshotsAndResolvesOnlySelectedFilesWhenUnavailable(bool snapshots)
    {
        var host = new MockFileSystem { IncludeListingSnapshots = snapshots };
        host.AddFile("/input/first.txt", "match\n");
        host.AddFile("/input/skipped.log", "match\n");
        host.AddFile("/input/skip.txt", "match\n");
        host.AddFile("/input/pruned/hidden.txt", "match\n");
        host.AddFile("/input/nested/second.txt", "match\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "-r", "--include=*.txt",
            "--exclude=skip*", "--exclude-dir=pruned", "match", "/input")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("/input/first.txt:match\n/input/nested/second.txt:match\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.PathInfoBatches);
        Assert.Equal(snapshots ? new[] { "/input" } : ["/input", "/input/first.txt", "/input/nested/second.txt"],
            host.ResolutionBatches.Select(batch => Assert.Single(batch).Path));
        Assert.Equal(new[] { "/input", "/input/nested" },
            host.DirectoryListingBatches.Select(batch => Assert.Single(batch).Path));
        Assert.All(host.DirectorySnapshotRequests, request => Assert.Equal(DirectorySnapshotRequest.CaptureAvailable, request));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Grep_ReadsTheVersionCapturedByRootResolution()
    {
        var host = new MockFileSystem();
        host.AddFile("/input", "original match\n");
        host.AfterResolveFiles = () => host.AddFile("/input", "replacement\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "match", "/input")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("original match\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("/input", Assert.Single(Assert.Single(host.ResolutionBatches)).Path);
        Assert.Empty(host.PathInfoBatches);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Grep_ReadsTheVersionCapturedByTheDirectoryListing()
    {
        var host = new MockFileSystem();
        host.AddFile("/input/first", "first match\n");
        host.AddFile("/input/second", "second match\n");
        host.AfterReadOpen = path =>
        {
            if (path.Path == "/input/first")
                host.AddFile("/input/second", "replacement\n");
            return Task.CompletedTask;
        };
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "-r", "match", "/input")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("/input/first:first match\n/input/second:second match\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("/input", Assert.Single(Assert.Single(host.ResolutionBatches)).Path);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-n", 2, "grep: /input.png: content denied\n")]
    [InlineData("-s", 2, "")]
    [InlineData("-I", 1, "")]
    [InlineData("--exclude=*.png", 1, "")]
    public async Task Grep_PreservesCaptureFailureWithoutRetryAndReportsItOnlyForSelectedFiles(
        string option, int exitCode, string diagnostic)
    {
        var error = new OperationError("content denied\n") { Kind = OperationErrorKind.PermissionDenied };
        var resolution = FilePathResolutionResult.Success(FilePathInfo.FromKind(FilePathKind.File)) with
        {
            File = FileSnapshotResult.Failure(error)
        };
        var host = new TestOperationVisitor([]) { PathResolutions = [resolution], RecordAppends = true };
        if (diagnostic.Length > 0)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", option, "match", "/input.png")));

        Assert.Equal(exitCode, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("/input.png", Assert.Single(Assert.Single(host.ResolutionBatches)).Path);
        Assert.Equal(diagnostic, string.Concat(host.Appends.Select(append => Utf8Text.Decode(append.Content))));
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Grep_PreservesCapturedReadOpenFailuresWithoutRetry(bool throws)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueFileOpenTask(throws
            ? Task.FromException<FileOpenResult>(new IOException("storage refused\n"))
            : Task.FromResult(FileOpenResult.Failed(new OperationError("storage refused\n"))));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "match", "/input")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("grep: /input: storage refused\n", Utf8Text.Decode(Assert.Single(host.Appends).Content));
        Assert.Equal("/input", Assert.Single(Assert.Single(host.ResolutionBatches)).Path);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Fact]
    public async Task Grep_PropagatesCancellationAfterCaptureWithoutOpeningTheFile()
    {
        using var cancellation = new CancellationTokenSource();
        var host = new MockFileSystem { AfterResolveFiles = cancellation.Cancel };
        host.AddFile("/input", "match\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "match", "/input")));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, cancellation.Token));

        Assert.Equal("/input", Assert.Single(Assert.Single(host.ResolutionBatches)).Path);
        Assert.Equal(0, host.ReadCallCount);
        Assert.Equal(0, host.OpenFileCount);
    }
}
