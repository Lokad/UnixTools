using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed partial class LsTests
{
    [Theory]
    [InlineData("-F", "link@\n", false)]
    [InlineData("-ld", "lr--r--r-- 7 link\n", false)]
    [InlineData("-p", "item\n", true)]
    [InlineData("-d", "link\n", false)]
    [InlineData("--file-type", "item\n", true)]
    [InlineData("--dereference-command-line-symlink-to-dir", "item\n", true)]
    public async Task DirectoryLinkOperandsDependOnListingMode(string option, string expected, bool follows)
    {
        var files = new MockFileSystem();
        var host = new TestOperationVisitor([]) { FileHost = files };
        host.EnqueuePathInfo(LinkInfo(FilePathKind.SymbolicLink, null, 7));
        if (follows)
        {
            host.EnqueuePathInfo(LinkInfo(FilePathKind.Directory, null, 0));
            host.EnqueueDirectoryEntries([new("item", FilePathKind.File)]);
        }
        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", option, "link")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, files.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(FileLinkFollowing.NoFollow, host.PathInfoRequests[0].LinkFollowing);
        Assert.Equal(follows ? 2 : 1, host.PathInfoRequests.Count);
        if (follows)
        {
            Assert.Equal(FileLinkFollowing.Follow, host.PathInfoRequests[1].LinkFollowing);
            Assert.Equal(host.PathInfoRequests[1], Assert.Single(host.DirectoryListingRequests));
        }
        else
            Assert.Empty(host.DirectoryListingRequests);
    }

    [Theory]
    [InlineData("-H", false)]
    [InlineData("-L", true)]
    [InlineData("-HL", true)]
    [InlineData("-LH", false)]
    [InlineData("--dereference", true)]
    [InlineData("--dereference-command-line", false)]
    public async Task FollowsOperandAndSelectsChildPolicyByLastOption(string option, bool followChildren)
    {
        var files = new MockFileSystem();
        var host = new TestOperationVisitor([]) { FileHost = files };
        host.EnqueuePathInfo(LinkInfo(FilePathKind.Directory, new FileIdentity(host, 1), 0));
        host.EnqueueDirectoryEntries([new("child", FilePathKind.SymbolicLink)]);
        if (followChildren)
        {
            host.EnqueuePathInfo(LinkInfo(FilePathKind.Directory, new FileIdentity(host, 2), 0));
            host.EnqueueDirectoryEntries([]);
        }
        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", "-RF", option, "link")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(followChildren ? "link:\nchild/\n\nlink/child:\n" : "link:\nchild@\n",
            files.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(followChildren ? 2 : 1, host.PathInfoRequests.Count);
        Assert.Equal(followChildren ? 2 : 1, host.DirectoryListingRequests.Count);
        Assert.All(host.PathInfoRequests, path => Assert.Equal(FileLinkFollowing.Follow, path.LinkFollowing));
        Assert.All(host.DirectoryListingRequests, path => Assert.Equal(FileLinkFollowing.Follow, path.LinkFollowing));
    }

    [Theory]
    [InlineData("-H", 2)]
    [InlineData("-L", 2)]
    [InlineData("-p", 0)]
    public async Task MissingTargetOnlyFailsWhenFollowIsRequired(string option, int status)
    {
        var files = new MockFileSystem();
        var host = new TestOperationVisitor([]) { FileHost = files };
        if (status == 0)
            host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.SymbolicLink));
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Missing));
        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", option, "dangling")));

        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(status == 0 ? "" : "ls: cannot access 'dangling': No such file or directory\n",
            files.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(status == 0 ? "dangling\n" : "", files.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.DirectoryListingRequests);
    }

    [Fact]
    public async Task UnavailableChildTargetKeepsTheLinkVisibleAlongsideFollowedLinks()
    {
        var files = new MockFileSystem();
        var host = new TestOperationVisitor([]) { FileHost = files };
        host.EnqueuePathInfo(LinkInfo(FilePathKind.Directory, null, 0));
        var link = LinkInfo(FilePathKind.SymbolicLink, null, 2).Metadata;
        host.EnqueueDirectoryResult(DirectoryListingResult.Success(
            [new("ok", FilePathKind.SymbolicLink), new("gone", FilePathKind.SymbolicLink)], [link, link]));
        host.EnqueuePathInfo(LinkInfo(FilePathKind.Directory, null, 0));
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Missing));
        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", "-LF", "d")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("gone@\nok/\n", files.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("ls: cannot access 'd/gone': No such file or directory\n", files.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(2, host.PathInfoBatches[1].Count);
    }

    [Fact]
    public async Task DirectoryGroupingDoesNotChangeTheKindOrDescendIntoLinks()
    {
        var files = new MockFileSystem();
        var host = new TestOperationVisitor([]) { FileHost = files };
        host.EnqueuePathInfo(LinkInfo(FilePathKind.Directory, null, 0));
        host.EnqueueDirectoryEntries([new("a", FilePathKind.Fifo), new("z", FilePathKind.SymbolicLink)]);
        host.EnqueuePathInfo(LinkInfo(FilePathKind.Directory, null, 0));
        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", "-RF", "--group-directories-first", "d")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("d:\nz@\na|\n", files.GetOutput(FileDescriptor.StdOut));
        Assert.Single(host.DirectoryListingRequests);
    }

    [Fact]
    public async Task ActiveAncestorsRejectCyclesButSiblingsCanVisitTheSameTarget()
    {
        var files = new MockFileSystem();
        var host = new TestOperationVisitor([]) { FileHost = files };
        var root = LinkInfo(FilePathKind.Directory, new FileIdentity(host, 1), 0);
        var target = LinkInfo(FilePathKind.Directory, new FileIdentity(host, 2), 0);
        host.EnqueuePathInfo(root);
        host.EnqueueDirectoryEntries([new("a", FilePathKind.SymbolicLink), new("b", FilePathKind.SymbolicLink)]);
        foreach (var _ in new[] { "a", "b" })
        {
            host.EnqueuePathInfo(target);
            host.EnqueueDirectoryEntries([new("back", FilePathKind.SymbolicLink)]);
        }
        host.EnqueuePathInfo(root);
        host.EnqueuePathInfo(root);
        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", "-RL", "d")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("d:\na\nb\n\nd/a:\nback\n\nd/b:\nback\n", files.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("ls: d/a/back: not listing already-listed directory\n" +
            "ls: d/b/back: not listing already-listed directory\n", files.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(3, host.DirectoryListingRequests.Count);
    }

    [Fact]
    public async Task StopsFollowingLinksWhenIdentitiesAreUnknown()
    {
        var files = new MockFileSystem();
        var host = new TestOperationVisitor([]) { FileHost = files };
        for (var index = 0; index <= 40; index++)
        {
            host.EnqueuePathInfo(LinkInfo(FilePathKind.Directory, null, 0));
            host.EnqueueDirectoryEntries([new("next", FilePathKind.SymbolicLink)]);
        }
        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", "-RL", "d")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("Too many levels of symbolic links", files.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(41, host.DirectoryListingRequests.Count);
    }

    private static FilePathInfo LinkInfo(FilePathKind kind, FileIdentity? identity, long bytes) =>
        new(kind, new FileMetadata(bytes, DateTimeOffset.UnixEpoch, FileAccessRights.Read,
            null, null, null, null, identity));
}
