using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class FindLinkTests
{
    [Theory]
    [InlineData(FilePathKind.Directory, "d", "d")]
    [InlineData(FilePathKind.File, "f", "f")]
    [InlineData(FilePathKind.Missing, "N", "l")]
    public async Task TargetKindReusesLookupAcrossFieldsAndPredicates(FilePathKind target, string marker, string xtype)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.SymbolicLink));
        host.EnqueuePathInfo(FilePathInfo.FromKind(target));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        Assert.Equal(0, await RunAsync(host, "link", "-printf", "%y:%Y:%2Y", "-xtype", xtype, "-printf", "%Y"));
        Assert.Equal(2, host.PathInfoRequests.Count);
        Assert.Equal(FileLinkFollowing.Follow, host.PathInfoRequests[1].LinkFollowing);
        Assert.Equal($"l:{marker}: {marker}{marker}", System.Text.Encoding.UTF8.GetString(host.Appends.SelectMany(a => a.Content).ToArray()));
    }

    [Theory]
    [InlineData(OperationErrorKind.NotFound, "missing\n", "N")]
    [InlineData(OperationErrorKind.NotDirectory, "bad parent\n", "N")]
    [InlineData(OperationErrorKind.PermissionDenied, "denied\n", "?")]
    [InlineData(OperationErrorKind.Unknown, "Too many levels of symbolic links\n", "?")]
    public async Task TargetLookupErrorsUseHostClassification(OperationErrorKind kind, string message, string marker)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.SymbolicLink));
        host.EnqueuePathInfoError(new OperationError(message) { Kind = kind });
        if (marker == "?")
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        Assert.Equal(0, await RunAsync(host, "link", "-printf", "%Y%Y"));
        Assert.Equal(2, host.PathInfoRequests.Count);
        Assert.Equal(marker == "?" ? 2 : 1, host.Appends.Count);
        Assert.Equal(FileDescriptor.StdOut, host.Appends[^1].Descriptor);
        Assert.Equal(marker + marker, System.Text.Encoding.UTF8.GetString(host.Appends[^1].Content));
        if (marker == "?")
            Assert.Equal(FileDescriptor.StdErr, host.Appends[0].Descriptor);
    }

    [Theory]
    [InlineData("-P", FilePathKind.SymbolicLink, FilePathKind.File, "l", "f")]
    [InlineData("-P", FilePathKind.SymbolicLink, FilePathKind.Missing, "l", "l")]
    [InlineData("-L", FilePathKind.File, FilePathKind.SymbolicLink, "f", "l")]
    [InlineData("-H", FilePathKind.File, FilePathKind.File, "f", "f")]
    [InlineData("-L", FilePathKind.Missing, FilePathKind.SymbolicLink, "l", "l")]
    public async Task XtypeComplementsTheActualRootPolicyAndCachesTheResult(string option,
        FilePathKind first, FilePathKind second, string type, string xtype)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(first));
        host.EnqueuePathInfo(FilePathInfo.FromKind(second));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        Assert.Equal(0, await RunAsync(host, option, "link", "-type", type, "-xtype", xtype, "-xtype", xtype + ",d"));
        Assert.Equal("link\n"u8.ToArray(), Assert.Single(host.Appends).Content);
        Assert.Equal(2, host.PathInfoRequests.Count);
        Assert.NotEqual(host.PathInfoRequests[0].LinkFollowing, host.PathInfoRequests[1].LinkFollowing);
    }

    [Fact]
    public async Task XtypeUsesTheListedLinkKindDuringALogicalWalk()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(DirectoryWithIdentity(new FileIdentity(host, 1)));
        host.EnqueueDirectoryEntries([new DirectoryEntry("child", FilePathKind.SymbolicLink)]);
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        Assert.Equal(0, await RunAsync(host, "-L", "d", "-mindepth", "1", "-type", "f", "-xtype", "l"));
        Assert.Equal("d/child\n"u8.ToArray(), Assert.Single(host.Appends).Content);
        Assert.Equal(2, host.PathInfoRequests.Count);
    }

    [Fact]
    public async Task XtypeAndAccessShareTheLinkTarget()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.SymbolicLink));
        host.EnqueuePathInfo(DirectoryWithIdentity(null));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        Assert.Equal(0, await RunAsync(host, "link", "-xtype", "d", "-readable"));
        Assert.Equal("link\n"u8.ToArray(), Assert.Single(host.Appends).Content);
        Assert.Equal(2, host.PathInfoRequests.Count);
        Assert.Empty(host.DirectoryListingRequests);
    }

    [Theory]
    [InlineData]
    [InlineData("-P")]
    [InlineData("-L", "-P")]
    public async Task PhysicalDeletionRemovesOnlyTheStartingLink(params string[] options)
    {
        var host = new TestOperationVisitor([]);
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.SymbolicLink));
        host.EnqueueDeleteFileResult(null);

        Assert.Equal(0, await RunAsync(host, [.. options, "link", "-delete"]));
        Assert.Equal(FileLinkFollowing.NoFollow, Assert.Single(host.PathInfoRequests).LinkFollowing);
        Assert.Equal("/link", Assert.Single(host.DeleteFileRequests).Path);
        Assert.Empty(host.DirectoryListingRequests);
        Assert.Empty(host.DirectoryDeletionRequests);
    }

    [Theory]
    [InlineData("-P", FileLinkFollowing.NoFollow, false)]
    [InlineData("-H", FileLinkFollowing.Follow, false)]
    [InlineData("-L", FileLinkFollowing.Follow, true)]
    public async Task TraversalDistinguishesRootAndChildPolicy(string option, FileLinkFollowing root, bool followChildren)
    {
        var host = new TestOperationVisitor([]);
        host.EnqueuePathInfo(DirectoryWithIdentity(new FileIdentity(host, 1)));
        host.EnqueueDirectoryEntries([new DirectoryEntry("nested", FilePathKind.SymbolicLink)]);
        if (followChildren)
            host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueueDeleteFileResult(null);

        Assert.Equal(0, await RunAsync(host, option, "link/", "-type", followChildren ? "f" : "l", "-delete"));
        var lookup = Assert.Single(host.DirectoryListingRequests);
        Assert.Equal("/link/", lookup.Path);
        Assert.Equal(root, lookup.LinkFollowing);
        Assert.Equal(root, host.PathInfoRequests[0].LinkFollowing);
        Assert.Equal(followChildren ? 2 : 1, host.PathInfoRequests.Count);
        if (followChildren)
            Assert.Equal(FileLinkFollowing.Follow, host.PathInfoRequests[1].LinkFollowing);
        Assert.Equal("/link/nested", Assert.Single(host.DeleteFileRequests).Path);
        Assert.Empty(host.DirectoryDeletionRequests);
    }

    [Theory]
    [InlineData("-L")]
    [InlineData("-H")]
    public async Task DanglingRootIsInspectedAsALink(string option)
    {
        var host = new TestOperationVisitor([]);
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Missing));
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.SymbolicLink));
        host.EnqueueDeleteFileResult(null);

        Assert.Equal(0, await RunAsync(host, option, "link", "-type", "l", "-delete"));
        Assert.Equal([FileLinkFollowing.Follow, FileLinkFollowing.NoFollow],
            host.PathInfoRequests.Select(request => request.LinkFollowing));
        Assert.Equal("/link", Assert.Single(host.DeleteFileRequests).Path);
        Assert.Empty(host.DirectoryListingRequests);
    }

    [Fact]
    public async Task DanglingChildIsInspectedAsALink()
    {
        var host = new TestOperationVisitor([]);
        host.EnqueuePathInfo(DirectoryWithIdentity(new FileIdentity(host, 1)));
        host.EnqueueDirectoryEntries([new DirectoryEntry("nested", FilePathKind.SymbolicLink)]);
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Missing));
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.SymbolicLink));
        host.EnqueueDeleteFileResult(null);

        Assert.Equal(0, await RunAsync(host, "-L", "dir", "-type", "l", "-delete"));
        Assert.Equal([FileLinkFollowing.Follow, FileLinkFollowing.Follow, FileLinkFollowing.NoFollow],
            host.PathInfoRequests.Select(request => request.LinkFollowing));
        Assert.Equal("/dir/nested", Assert.Single(host.DeleteFileRequests).Path);
        Assert.Empty(host.DirectoryDeletionRequests);
    }

    [Fact]
    public async Task IncompleteFollowedDirectoryProtectsAllEntries()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(DirectoryWithIdentity(new FileIdentity(host, 1)));
        host.EnqueueDirectoryResult(DirectoryListingResult.Incomplete(
            [new DirectoryEntry("known", FilePathKind.File)], new OperationError("Permission denied\n")));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(1, await RunAsync(host, "-L", "link", "-delete"));
        Assert.Equal(FileLinkFollowing.Follow, Assert.Single(host.DirectoryListingRequests).LinkFollowing);
        Assert.Empty(host.DeleteFileRequests);
        Assert.Empty(host.DirectoryDeletionRequests);
        Assert.Equal(FileDescriptor.StdErr, Assert.Single(host.Appends).Descriptor);
    }

    [Fact]
    public async Task FollowDetectsDirectoryLoopAndProtectsAncestors()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(DirectoryWithIdentity(new FileIdentity(host, 1)));
        host.EnqueueDirectoryEntries([new DirectoryEntry("back", FilePathKind.SymbolicLink)]);
        host.EnqueuePathInfo(DirectoryWithIdentity(new FileIdentity(host, 1)));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(1, await RunAsync(host, "dir", "-follow", "-delete"));
        Assert.Single(host.DirectoryListingRequests);
        Assert.Empty(host.DirectoryDeletionRequests);
        Assert.Empty(host.DeleteFileRequests);
        Assert.Equal(FileDescriptor.StdErr, Assert.Single(host.Appends).Descriptor);
    }

    [Fact]
    public async Task TwoSiblingLinksCanVisitTheSameDirectory()
    {
        var host = new TestOperationVisitor([]);
        host.EnqueuePathInfo(DirectoryWithIdentity(new FileIdentity(host, 1)));
        host.EnqueueDirectoryEntries([new DirectoryEntry("a", FilePathKind.SymbolicLink),
            new DirectoryEntry("b", FilePathKind.SymbolicLink)]);
        for (var i = 0; i < 2; i++)
        {
            host.EnqueuePathInfo(DirectoryWithIdentity(new FileIdentity(host, 2)));
            host.EnqueueDirectoryEntries([]);
        }

        Assert.Equal(0, await RunAsync(host, "-L", "dir", "-type", "l"));
        Assert.Equal(["/dir", "/dir/a", "/dir/b"], host.DirectoryListingRequests.Select(r => r.Path));
    }

    [Fact]
    public async Task MissingIdentitiesStillBoundFollowedLinks()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        for (var i = 0; i <= 40; i++)
        {
            host.EnqueuePathInfo(DirectoryWithIdentity(null));
            host.EnqueueDirectoryEntries([new DirectoryEntry("link", FilePathKind.SymbolicLink)]);
        }
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(1, await RunAsync(host, "-L", "dir", "-delete"));
        Assert.Equal(41, host.DirectoryListingRequests.Count);
        Assert.Empty(host.DirectoryDeletionRequests);
        Assert.Empty(host.DeleteFileRequests);
        Assert.Equal(FileDescriptor.StdErr, Assert.Single(host.Appends).Descriptor);
    }

    [Fact]
    public async Task InvalidEntryDoesNotAuthorizeParentDeletion()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        host.EnqueueDirectoryEntries([new DirectoryEntry("..", FilePathKind.Directory),
            new DirectoryEntry("bad\tname", FilePathKind.File), new DirectoryEntry("ok", FilePathKind.File)]);
        host.EnqueueDeleteFileResult(null);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(1, await RunAsync(host, "dir", "-delete"));
        Assert.Equal("/dir/ok", Assert.Single(host.DeleteFileRequests).Path);
        Assert.Empty(host.DirectoryDeletionRequests);
        Assert.Equal(FileDescriptor.StdErr, Assert.Single(host.Appends).Descriptor);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecDirRequiresMatchingParentIdentitiesAcrossDotDot(bool sameParent)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueuePathInfo(DirectoryWithIdentity(new FileIdentity(host, 1)));
        host.EnqueuePathInfo(DirectoryWithIdentity(new FileIdentity(host, sameParent ? 1 : 2)));
        host.EnqueueCommandExitCode(0);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var status = await RunAsync(host, "link/../a", "-execdir", "echo", "{}", "+");
        Assert.True(status == (sameParent ? 0 : 1), string.Join(",", host.Appends.Select(a =>
            System.Text.Encoding.UTF8.GetString(a.Content))));
        Assert.Equal(sameParent ? 1 : 0, host.CommandNames.Count);
        Assert.Equal(sameParent ? 0 : 1, host.Appends.Count);
    }

    [Fact]
    public async Task MissingRootDoesNotSuppressLaterWork()
    {
        var host = new MockFileSystem();
        host.AddFile("/ok", "x");
        Assert.Equal(1, await RunAsync(host, "missing", "/ok", "-print"));
        Assert.Equal("/ok\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("find: missing: No such file or directory\n", host.GetOutput(FileDescriptor.StdErr));
    }

    private static FilePathInfo DirectoryWithIdentity(FileIdentity? identity) =>
        new(FilePathKind.Directory, new FileMetadata(0, DateTimeOffset.UnixEpoch, FileAccessRights.Read,
            null, null, null, null, identity));

    private static Task<int> RunAsync(IShellHost host, params string[] args)
    {
        var invocation = new CommandInvocation("find", args.Select(ShellValue.FromText).ToArray(),
            ShellPath.Root, [], null, null, null);
        return Assert.IsType<Find>(Find.TryParse(invocation)).ExecuteAsync(host, CancellationToken.None);
    }
}
