using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class VerboseFileTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task IgnoreNonEmptyRequiresTypedCauseAndNeverAttemptsItsParent(bool typed)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        var error = new OperationError("Directory not empty\n");
        host.EnqueueDirectoryDeletionResult(typed ? error with { Kind = OperationErrorKind.DirectoryNotEmpty } : error);
        if (!typed)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Rmdir>(Rmdir.TryParse(
            BuildInvocation("rmdir", "-p", "--ignore-fail-on-non-empty", "parent/nonempty")));

        Assert.Equal(typed ? 0 : 1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("/parent/nonempty", Assert.Single(host.DirectoryDeletionRequests).Path);
        Assert.Equal(typed ? 0 : 1, host.Appends.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TerminalOutputAfterChildRemovalLeavesSiblingsAndParent(bool failure)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        host.EnqueueDirectoryEntries([new("first", FilePathKind.File), new("next", FilePathKind.File)]);
        host.EnqueueDeleteFileResult(null);
        host.EnqueueAppendResult(failure
            ? DescriptorWriteResult.Failure(new OperationError("write failed\n")) : DescriptorWriteResult.Closed);
        if (failure)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Rm>(Rm.TryParse(BuildInvocation("rm", "-rv", "d", "later")));

        Assert.Equal(failure ? 1 : 0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("/d/first", Assert.Single(host.DeleteFileRequests).Path);
        Assert.Empty(host.DirectoryDeletionRequests);
        Assert.Equal("removed 'd/first'\n"u8.ToArray(), host.Appends[0].Content);
        Assert.Equal(failure ? 2 : 1, host.Appends.Count);
        if (failure)
            Assert.Equal("rm: write failed\n"u8.ToArray(), host.Appends[1].Content);
    }

    [Fact]
    public async Task MakeParentsKeepsEarlierReportOnFailureAndContinuesNextOperand()
    {
        var files = new MockFileSystem();
        var host = new TestOperationVisitor([])
        {
            FileHost = files,
            DirectoryCreationOverride = lookup => lookup.Path == "/x/y"
                ? new DirectoryCreationResult.Failed(new OperationError("denied\n"))
                : new DirectoryCreationResult.Created()
        };
        var tool = Assert.IsType<Mkdir>(Mkdir.TryParse(BuildInvocation("mkdir", "-pv", "x/y/z", "later")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("mkdir: created directory 'x'\nmkdir: created directory 'later'\n",
            files.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("mkdir: x/y/z: denied\n", files.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(new[] { "/x", "/x/y", "/later" }, host.DirectoryCreationRequests.Select(item => item.Path));
    }

    [Fact]
    public async Task FailedAnnouncementBeforeRmdirLeavesDirectoryIntact()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueAppendResult(DescriptorWriteResult.Failure(new OperationError("failed\n")));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Rmdir>(Rmdir.TryParse(BuildInvocation("rmdir", "-v", "dir")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.DirectoryDeletionRequests);
        Assert.Equal("rmdir: failed\n"u8.ToArray(), host.Appends[1].Content);
    }
}
