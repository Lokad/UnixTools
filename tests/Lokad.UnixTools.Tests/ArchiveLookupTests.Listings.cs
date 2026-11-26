using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed partial class ArchiveLookupTests
{
    [Theory]
    [InlineData("tar", false)]
    [InlineData("tar", true)]
    [InlineData("zip", false)]
    [InlineData("zip", true)]
    public async Task Creation_UsesTheNullDeviceInsteadOfItsBackingEntry(string command, bool backingDirectory)
    {
        var host = new BasicShellHost(TreeSource.Source(TreeSource.Directory("dev", backingDirectory
            ? TreeSource.Directory("null", TreeSource.File("hidden", "hidden"))
            : TreeSource.File("null", "backing content", DateTimeOffset.UnixEpoch.AddYears(50)))),
            StandardShellTools.Registry, new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));

        Assert.Equal(0, await SnapshotTool(command, recursive: true, "/dev/./").ExecuteAsync(host, CancellationToken.None));

        var archived = Assert.Single(await ReadContentsAsync(command, host.StandardOutput.Content.ToArray()));
        Assert.Equal("dev/null", archived.Key);
        Assert.Empty(archived.Value.Content);
        Assert.Equal(command == "tar" ? DateTimeOffset.UnixEpoch.DateTime : new DateTime(1980, 1, 1),
            archived.Value.ModifiedAt.DateTime);
        Assert.Empty(host.StandardError.TextContent);
    }

    [Theory]
    [InlineData("tar", false)]
    [InlineData("tar", true)]
    [InlineData("zip", false)]
    [InlineData("zip", true)]
    public async Task Creation_ReusesListedMetadataAndSnapshotsAfterReplacementOrDeletion(string command, bool delete)
    {
        var host = new MockFileSystem();
        var modifiedAt = new DateTimeOffset(2020, 1, 2, 3, 4, 6, TimeSpan.Zero);
        host.AddFile("/input/nested/file", "original", modifiedAt);
        var changed = false;
        host.AfterListDirectory = async path =>
        {
            if (path.Path != "/input/nested")
                return;
            changed = true;
            if (delete)
                Assert.Null(await host.DeleteFileAsync(new FileEntryPath(path.Child("file")), CancellationToken.None));
            else
                host.AddFile("/input/nested/file", "replacement with a different length", modifiedAt.AddDays(1));
        };

        Assert.Equal(0, await SnapshotTool(command, recursive: true, "/input").ExecuteAsync(host, CancellationToken.None));

        Assert.True(changed);
        var archived = Assert.Single(await ReadContentsAsync(command, host.GetOutputBytes(FileDescriptor.StdOut)));
        Assert.Equal("input/nested/file", archived.Key);
        Assert.Equal("original", archived.Value.Content);
        Assert.Equal(modifiedAt.DateTime, archived.Value.ModifiedAt.DateTime);
        Assert.Equal("/input", Assert.Single(Assert.Single(host.ResolutionBatches)).Path);
        Assert.DoesNotContain(host.PathInfoBatches, batch => batch.Request != FilePathInfoRequest.KindOnly);
        Assert.Equal(2, host.DirectoryListingBatches.Count);
        Assert.All(host.DirectoryMetadataRequests, request => Assert.Equal(DirectoryMetadataRequest.Available, request));
        Assert.All(host.DirectorySnapshotRequests, request => Assert.Equal(DirectorySnapshotRequest.CaptureAvailable, request));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("tar", false, true)]
    [InlineData("tar", true, false)]
    [InlineData("zip", false, true)]
    [InlineData("zip", true, false)]
    public async Task Creation_ResolvesBothMetadataAndSnapshotWhenEitherIsUnavailable(
        string command, bool metadataAvailable, bool snapshotAvailable)
    {
        var host = new MockFileSystem { IncludeListingMetadata = metadataAvailable, IncludeListingSnapshots = snapshotAvailable };
        var modifiedAt = new DateTimeOffset(2020, 1, 2, 3, 4, 6, TimeSpan.Zero);
        host.AddFile("/input/file", "old", modifiedAt.AddDays(-1));
        host.AfterListDirectory = _ =>
        {
            host.AddFile("/input/file", "replacement", modifiedAt);
            return Task.CompletedTask;
        };

        Assert.Equal(0, await SnapshotTool(command, recursive: true, "/input").ExecuteAsync(host, CancellationToken.None));

        var archived = Assert.Single(await ReadContentsAsync(command, host.GetOutputBytes(FileDescriptor.StdOut))).Value;
        Assert.Equal("replacement", archived.Content);
        Assert.Equal(modifiedAt.DateTime, archived.ModifiedAt.DateTime);
        Assert.Equal(new[] { "/input", "/input/file" }, host.ResolutionBatches.SelectMany(batch => batch).Select(path => path.Path));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("tar", FilePathKind.File, true)]
    [InlineData("zip", FilePathKind.File, true)]
    [InlineData("tar", FilePathKind.File, false)]
    [InlineData("zip", FilePathKind.File, false)]
    [InlineData("tar", FilePathKind.SymbolicLink, true)]
    [InlineData("zip", FilePathKind.SymbolicLink, true)]
    public async Task Creation_ResolvesUnknownSizesOnlyWhenRequiredAndAlwaysFollowsLinks(
        string command, FilePathKind listedKind, bool metadataAvailable)
    {
        var files = new MockFileSystem { PreparedReadSizeKnown = false };
        var modifiedAt = new DateTimeOffset(2020, 1, 2, 3, 4, 6, TimeSpan.Zero);
        files.AddFile("/input/file", "old", modifiedAt);
        var lookup = new FilePathLookup(new ShellPath("/input/file"), FileLinkFollowing.Follow);
        var old = await files.ResolveFileAsync(lookup, CancellationToken.None);
        files.AddFile("/input/file", "replacement", modifiedAt.AddDays(1));
        var current = (await files.ResolvePathsAsync([lookup], FilePathInfoRequest.Metadata,
            FileSnapshotRequest.Capture, CancellationToken.None))[0];
        var host = new TestOperationVisitor([]) { FileHost = files, PathResolutions = [current], RecordAppends = true };
        host.EnqueuePathInfo(Info(FilePathKind.Directory, null));
        host.EnqueuePathInfo(current.Info);
        host.EnqueueDirectoryResult(DirectoryListingResult.Success(
            [new DirectoryEntry("file", listedKind) { Snapshot = listedKind == FilePathKind.File ? old.File?.Snapshot : null }],
            [metadataAvailable ? new FileMetadata(null, modifiedAt, FileAccessRights.Read, null, null, null, null, null) : null]));
        for (var i = 0; i < 32; i++)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(0, await SnapshotTool(command, recursive: true, "/input").ExecuteAsync(host, CancellationToken.None));

        var reused = command == "zip" && listedKind == FilePathKind.File && metadataAvailable;
        var archived = Assert.Single(await ReadContentsAsync(command, host.Appends.SelectMany(append => append.Content).ToArray())).Value;
        Assert.Equal(reused ? "old" : "replacement", archived.Content);
        Assert.Equal((reused ? modifiedAt : modifiedAt.AddDays(1)).DateTime, archived.ModifiedAt.DateTime);
        Assert.Equal(reused ? new[] { "/input" } : ["/input", "/input/file"],
            host.ResolutionBatches.SelectMany(batch => batch).Select(path => path.Path));
        if (!reused)
            Assert.Equal(lookup, Assert.Single(host.ResolutionBatches[^1]));
        Assert.Equal(0, files.OpenFileCount);
        Assert.DoesNotContain(host.Appends, append => append.Descriptor == FileDescriptor.StdErr);
    }
}
