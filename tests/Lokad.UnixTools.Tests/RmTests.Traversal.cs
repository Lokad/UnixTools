using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed partial class RmTests
{
    [Theory]
    [InlineData("rm /missing/../file", 1)]
    [InlineData("rm -f /missing/../file", 0)]
    [InlineData("rm -rf /missing/../file", 0)]
    [InlineData("rm /file/", 1)]
    [InlineData("rm -f /file/", 1)]
    [InlineData("rm -rf /file/", 1)]
    [InlineData("rm -r /file/../dir", 1)]
    [InlineData("rm -rf /file/../dir", 1)]
    public async Task Rm_InvalidTraversalPreservesTheTree(string script, int expectedExit)
    {
        var host = new BasicShellHost(TreeSource.Source(TreeSource.File("file", "keep"),
            TreeSource.Directory("dir", TreeSource.File("child", "keep"))),
            StandardShellTools.Registry, new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));

        Assert.Equal(expectedExit, (await host.RunAsync(script, CancellationToken.None)).ExitCode);

        Assert.Empty(host.FileTree.GetDiff().Changes);
        Assert.Equal(expectedExit == 0, host.StandardError.TextContent.Length == 0);
    }

    [Theory]
    [InlineData("rm /dir/../file")]
    [InlineData("rm /../file")]
    [InlineData("rm -r /dir/../file")]
    public async Task Rm_ValidTraversalRemovesOnlyTheFile(string script)
    {
        var host = new BasicShellHost(TreeSource.Source(TreeSource.File("file", "remove"), TreeSource.Directory("dir")),
            StandardShellTools.Registry, new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));

        Assert.Equal(0, (await host.RunAsync(script, CancellationToken.None)).ExitCode);

        var change = Assert.Single(host.FileTree.GetDiff().Changes);
        Assert.Equal("/file", change.Path.Path);
        Assert.Equal(TreeChangeKind.FileDeleted, change.Kind);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rm_DeletesLinkEntriesWithoutResolvingTheirTargets(bool recursive)
    {
        var host = new TestOperationVisitor([]);
        if (recursive)
            host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.SymbolicLink));
        host.EnqueueDeleteFileResult(null);
        var invocation = recursive
            ? BuildInvocation("rm", "-r", "alias/../link")
            : BuildInvocation("rm", "alias/../link");

        Assert.Equal(0, await Assert.IsType<Rm>(Rm.TryParse(invocation)).ExecuteAsync(host, CancellationToken.None));

        var deletion = Assert.Single(host.DeleteFileRequests);
        Assert.Equal("/alias/../link", deletion.Path);
        if (recursive)
            Assert.Equal(new FilePathLookup(deletion, FileLinkFollowing.NoFollow), Assert.Single(host.PathInfoRequests));
        else
            Assert.Empty(host.PathInfoRequests);
        Assert.Empty(host.DirectoryListingRequests);
        Assert.Empty(host.ResolutionBatches);
    }
}
