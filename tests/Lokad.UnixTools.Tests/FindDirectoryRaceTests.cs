using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class FindDirectoryRaceTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(0, "-ignore_readdir_race")]
    [InlineData(0, "-ignore_readdir_race", "-ignore_readdir_race")]
    [InlineData(1, "-ignore_readdir_race", "-noignore_readdir_race")]
    [InlineData(0, "-ignore_readdir_race", "-noignore_readdir_race", "-ignore_readdir_race")]
    public async Task VanishedEntryCannotMatchAnEmptyFileOrSuppressLaterSiblings(int status, params string[] flags)
    {
        var files = new MockFileSystem();
        var host = Listing(files);
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Missing));
        host.EnqueuePathInfo(EmptyFile());

        Assert.Equal(status, await RunAsync(host, ["d", .. flags, "-type", "f", "-size", "0", "-print"]));
        Assert.Equal("d/kept\n", files.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(status != 0, files.GetOutput(FileDescriptor.StdErr).Contains("d/gone", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(OperationErrorKind.NotFound, 0)]
    [InlineData(OperationErrorKind.PermissionDenied, 1)]
    [InlineData(OperationErrorKind.Unknown, 1)]
    public async Task OnlyTypedDisappearanceIsSilentAndNegationCannotTriggerDeletion(OperationErrorKind kind, int status)
    {
        var files = new MockFileSystem();
        var host = Listing(files);
        host.EnqueuePathInfoError(new OperationError("lookup failed\n") { Kind = kind });
        host.EnqueuePathInfo(EmptyFile());

        Assert.Equal(status, await RunAsync(host, "d", "-ignore_readdir_race", "-type", "f", "!", "-empty", "-delete"));
        Assert.Empty(host.DeleteFileRequests);
        Assert.Equal(status != 0, files.GetOutput(FileDescriptor.StdErr).Contains("lookup failed", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("-ignore_readdir_race")]
    [InlineData("-noignore_readdir_race")]
    public async Task MissingStartIsAlwaysDiagnosed(string flag)
    {
        var host = new MockFileSystem();
        Assert.Equal(1, await RunAsync(host, "missing", flag));
        Assert.Contains("missing", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-ignore_readdir_race", OperationErrorKind.NotFound, 0)]
    [InlineData("-noignore_readdir_race", OperationErrorKind.NotFound, 1)]
    [InlineData("-ignore_readdir_race", OperationErrorKind.PermissionDenied, 1)]
    public async Task DeleteAcceptsOnlyVanishedEntriesAfterSuccessfulLookup(
        string flag, OperationErrorKind kind, int status)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueueDeleteFileResult(new OperationError("delete failed\n") { Kind = kind });
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(status, await RunAsync(host, "file", flag, "-delete", "-print"));
        Assert.Single(host.DeleteFileRequests);
        var write = Assert.Single(host.Appends);
        Assert.Equal(status == 0 ? FileDescriptor.StdOut : FileDescriptor.StdErr, write.Descriptor);
        if (status == 0)
            Assert.Equal("file\n"u8.ToArray(), write.Content);
    }

    private static FilePathInfo EmptyFile() => new(FilePathKind.File,
        new FileMetadata(0, DateTimeOffset.UnixEpoch, FileAccessRights.Read, null, null, null, null, null));

    private static TestOperationVisitor Listing(MockFileSystem files)
    {
        var host = new TestOperationVisitor([]) { FileHost = files };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        host.EnqueueDirectoryEntries([new DirectoryEntry("gone", FilePathKind.File), new DirectoryEntry("kept", FilePathKind.File)]);
        return host;
    }

    private static Task<int> RunAsync(IShellHost host, params string[] args) =>
        Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", args))).ExecuteAsync(host, CancellationToken.None);
}
