using System.Text;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed partial class CpTests
{
    [Theory]
    [InlineData(true, "cp: src: cannot preserve symbolic links\n")]
    [InlineData(false, "cp: src/link: cannot preserve symbolic links\n")]
    public async Task RecursiveCopyRejectsUnsupportedLinksBeforeCreatingTargets(bool rootLink, string expected)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Missing));
        host.EnqueuePathInfo(FilePathInfo.FromKind(rootLink ? FilePathKind.SymbolicLink : FilePathKind.Directory));
        if (!rootLink)
            host.EnqueueDirectoryEntries([new("file", FilePathKind.File), new("link", FilePathKind.SymbolicLink)]);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Cp>(Cp.TryParse(BuildInvocation("cp", "-r", "src", "target")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(FileLinkFollowing.NoFollow, host.PathInfoRequests[1].LinkFollowing);
        Assert.All(host.DirectoryListingRequests, path => Assert.Equal(FileLinkFollowing.NoFollow, path.LinkFollowing));
        Assert.Equal(expected, Encoding.UTF8.GetString(Assert.Single(host.Appends).Content));
        Assert.Empty(host.DirectoryCreationRequests);
        Assert.Empty(host.CopyRequests);
    }

    [Fact]
    public async Task RecursiveCopyKeepsNoFollowAtTheMutationBoundary()
    {
        var host = new TestOperationVisitor([])
        {
            DirectoryCreationOverride = _ => new DirectoryCreationResult.Created()
        };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Missing));
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        host.EnqueueDirectoryEntries([new("sub", FilePathKind.Directory)]);
        host.EnqueueDirectoryEntries([new("file", FilePathKind.File)]);
        host.EnqueueCopyResult(null);
        var tool = Assert.IsType<Cp>(Cp.TryParse(BuildInvocation("cp", "-R", "src", "target")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.All(host.DirectoryListingRequests, path => Assert.Equal(FileLinkFollowing.NoFollow, path.LinkFollowing));
        Assert.Equal(FileLinkFollowing.NoFollow, Assert.Single(host.CopyRequests).Source.LinkFollowing);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecursiveCopyRejectsDifferentOrUnknownDirectoryIdentity(bool unknownIdentity)
    {
        // This host throws on creation, so rejection must happen before any mutation.
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        var scope = new object();
        foreach (var key in new[] { "physical", "lexical" })
            host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Directory,
                new FileMetadata(null, DateTimeOffset.UnixEpoch, FileAccessRights.None, null, null, null, null,
                    unknownIdentity ? null : new FileIdentity(scope, key))));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Cp>(Cp.TryParse(BuildInvocation("cp", "-r", "/src/child/..", "/out")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Empty(host.CopyRequests);
        Assert.Contains("use a path without '..'", Encoding.UTF8.GetString(Assert.Single(host.Appends).Content));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ParentsRejectsDivergingLinkTraversalBeforeCreatingDirectories(bool nested, bool unknownIdentity)
    {
        // Source traversal is valid. At the destination, alias is a directory link
        // whose parent differs from /out. Neither /out/new nor its file may be created.
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory)); // destination
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File)); // source file
        if (nested)
            host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory)); // destination alias/sub
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.SymbolicLink)); // destination alias
        var scope = new object();
        foreach (var key in new[] { "physical", "out" })
            host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Directory,
                new FileMetadata(null, DateTimeOffset.UnixEpoch, FileAccessRights.None, null, null, null, null,
                    unknownIdentity ? null : new FileIdentity(scope, key))));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var source = nested ? "alias/sub/../../new/file" : "alias/../new/file";
        var invocation = new CommandInvocation("cp",
            [ShellValue.FromText("--parents"), ShellValue.FromText(source), ShellValue.FromText("/out")],
            new ShellPath("/input"), [], null, null, null);

        Assert.Equal(1, await Assert.IsType<Cp>(Cp.TryParse(invocation)).ExecuteAsync(host, CancellationToken.None));

        Assert.Empty(host.CopyRequests);
        Assert.Contains("use a path without '..'", Encoding.UTF8.GetString(Assert.Single(host.Appends).Content));
    }

    [Fact]
    public async Task ParentsAcceptsLinkTraversalToTheSameParent()
    {
        var host = new TestOperationVisitor([])
        {
            DirectoryCreationOverride = _ => new DirectoryCreationResult.AlreadyExistsAsDirectory()
        };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory)); // destination
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.SymbolicLink)); // destination alias
        var directory = new FilePathInfo(FilePathKind.Directory,
            new FileMetadata(null, DateTimeOffset.UnixEpoch, FileAccessRights.None, null, null, null, null,
                new FileIdentity(new object(), "out")));
        host.EnqueuePathInfo(directory);
        host.EnqueuePathInfo(directory);
        host.EnqueueCopyResult(null);
        var invocation = new CommandInvocation("cp",
            [ShellValue.FromText("--parents"), ShellValue.FromText("alias/../file"), ShellValue.FromText("/out")],
            new ShellPath("/input"), [], null, null, null);

        Assert.Equal(0, await Assert.IsType<Cp>(Cp.TryParse(invocation)).ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("/out/alias/../file", Assert.Single(host.CopyRequests).Destination.Path);
    }
}
