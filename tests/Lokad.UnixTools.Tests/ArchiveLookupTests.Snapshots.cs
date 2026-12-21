using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed partial class ArchiveLookupTests
{
    [Theory]
    [InlineData("tar", false, false)]
    [InlineData("tar", false, true)]
    [InlineData("tar", true, false)]
    [InlineData("tar", true, true)]
    [InlineData("zip", false, false)]
    [InlineData("zip", false, true)]
    [InlineData("zip", true, false)]
    [InlineData("zip", true, true)]
    public async Task Creation_UsesInspectedVersionAfterReplacementOrDeletion(string command, bool recursive, bool delete)
    {
        // Exercise combined resolution when recursive listings cannot supply a snapshot.
        var host = new MockFileSystem { IncludeListingSnapshots = false };
        var modifiedAt = new DateTimeOffset(2020, 1, 2, 3, 4, 6, TimeSpan.Zero);
        host.AddFile("/input/file", "original", modifiedAt);
        var changed = false;
        host.AfterGetPathInfo = async (path, request) =>
        {
            if (changed || path.Path != "/input/file" || request == FilePathInfoRequest.KindOnly)
                return;
            changed = true;
            if (delete)
                Assert.Null(await host.DeleteFileAsync(new FileEntryPath(path), CancellationToken.None));
            else
                host.AddFile(path.Path, "replacement with a different length", modifiedAt.AddDays(1));
        };

        Assert.Equal(0, await SnapshotTool(command, recursive, recursive ? "/input" : "/input/file")
            .ExecuteAsync(host, CancellationToken.None));

        Assert.True(changed);
        var contents = await ReadContentsAsync(command, host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal("input/file", Assert.Single(contents).Key);
        Assert.Equal("original", contents["input/file"].Content);
        // ZIP preserves timestamp fields without retaining the original offset.
        Assert.Equal(modifiedAt.DateTime, contents["input/file"].ModifiedAt.DateTime);
        Assert.Single(host.ResolutionBatches.SelectMany(batch => batch), path => path.Path == "/input/file");
        Assert.DoesNotContain(host.PathInfoBatches, batch => batch.Request != FilePathInfoRequest.KindOnly);
        Assert.Equal(0, host.OpenFileCount);
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("tar", false)]
    [InlineData("zip", false)]
    [InlineData("zip", true)]
    public async Task Creation_PreservesCaptureFailuresWithoutOpeningOrRetrying(string command, bool recursive)
    {
        const string detail = "provider refused \r\n\n";
        var resolution = FilePathResolutionResult.Success(Info(FilePathKind.File, null)) with
        {
            File = FileSnapshotResult.Failure(new OperationError(detail) { Kind = OperationErrorKind.PermissionDenied })
        };
        var host = new TestOperationVisitor([]) { PathResolutions = [resolution], RecordAppends = true };
        for (var i = 0; i < 16; i++)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(command == "tar" ? 2 : 1, await SnapshotTool(command, recursive, "/input").ExecuteAsync(host, CancellationToken.None));

        Assert.Equal($"{command}: /input: {detail}", string.Concat(host.Appends
            .Where(append => append.Descriptor == FileDescriptor.StdErr).Select(append => Utf8Text.Decode(append.Content))));
        Assert.Equal("/input", Assert.Single(Assert.Single(host.ResolutionBatches)).Path);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("tar", false)]
    [InlineData("zip", false)]
    [InlineData("zip", true)]
    public async Task Creation_CancellationAfterCaptureDoesNotOpenContent(string command, bool recursive)
    {
        using var cancellation = new CancellationTokenSource();
        var host = new MockFileSystem { AfterResolveFiles = cancellation.Cancel };
        host.AddFile("/input", "original");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SnapshotTool(command, recursive, "/input")
            .ExecuteAsync(host, cancellation.Token));

        Assert.Single(host.ResolutionBatches);
        Assert.Empty(host.ReadDescriptors);
        Assert.Equal(0, host.OpenFileCount);
    }

    private static IShellTool SnapshotTool(string command, bool recursive, string path)
    {
        string[] arguments = command == "tar" ? ["-cf", "-", path]
            : recursive ? ["-r", "-", path] : ["-", path];
        var invocation = new CommandInvocation(command, arguments.Select(ShellValue.FromText).ToArray(),
            ShellPath.Root, [], null, null, null);
        return Assert.IsAssignableFrom<IShellTool>(command == "tar" ? Tar.TryParse(invocation) : Zip.TryParse(invocation));
    }
}
