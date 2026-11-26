using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed partial class MvTests
{
    [Theory]
    [InlineData(FilePathKind.File)]
    [InlineData(FilePathKind.Directory)]
    [InlineData(FilePathKind.SymbolicLink)]
    public async Task Mv_PreservesTraversalAndFinalEntriesForEveryKind(FilePathKind sourceKind)
    {
        var host = new TestOperationVisitor([]);
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Missing));
        host.EnqueuePathInfo(FilePathInfo.FromKind(sourceKind));
        host.EnqueueRenameResult(null);
        var tool = Assert.IsType<Mv>(Mv.TryParse(BuildInvocation("mv", "/alias/../source", "/target")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        var request = Assert.Single(host.RenameRequests);
        Assert.Equal("/alias/../source", request.Source.Path);
        Assert.Equal("/target", request.Destination.Path);
        Assert.Equal(FileOverwriteMode.ReplaceExisting, request.Mode);
        Assert.Empty(host.DirectoryCreationRequests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Mv_DelegatesWholeDirectoryToOneRename(bool fail)
    {
        var host = new MockFileSystem();
        host.AddFile("/src/nested/file", "content");
        var requests = new List<(string, string)>();
        host.RenameEntryError = (source, destination, _) =>
        {
            requests.Add((source.Path, destination.Path));
            return fail ? new FileTransferError(new OperationError("rename denied\n"), FileTransferOperand.Operation) : null;
        };
        host.BeforeListDirectory = _ => throw new InvalidOperationException("mv must not enumerate the subtree.");
        host.CreateDirectoryOverride = _ => throw new InvalidOperationException("mv must not create directories.");
        host.BeforeDeleteDirectory = _ => throw new InvalidOperationException("mv must not delete directories.");
        var tool = Assert.IsType<Mv>(Mv.TryParse(BuildInvocation("mv", "/src", "/dest")));

        Assert.Equal(fail ? 1 : 0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal([("/src", "/dest")], requests);
        Assert.Equal("content", await ReadFileAsync(host, fail ? "/src/nested/file" : "/dest/nested/file"));
        Assert.Equal(fail ? "mv: /src -> /dest: rename denied\n" : "", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Mv_NoClobberPreservesDestinationCreatedInsideRename(bool directoryCollision)
    {
        var host = new MockFileSystem();
        host.AddFile("/src/file", "source");
        host.RenameEntryError = (_, destination, _) =>
        {
            if (directoryCollision)
                host.AddDirectory(destination.Path);
            else
                host.AddFile(destination.Path, "concurrent");
            return null;
        };
        var tool = Assert.IsType<Mv>(Mv.TryParse(BuildInvocation("mv", "-n", "/src", "/dest")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("source", await ReadFileAsync(host, "/src/file"));
        Assert.False(host.FileExists("/dest/file"));
        if (!directoryCollision)
            Assert.Equal("concurrent", await ReadFileAsync(host, "/dest"));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Mv_PropagatesRenameCancellationWithoutCleanup()
    {
        using var cancellation = new CancellationTokenSource();
        var host = new MockFileSystem();
        host.AddFile("/src/file", "content");
        host.RenameEntryError = (_, _, token) =>
        {
            cancellation.Cancel();
            token.ThrowIfCancellationRequested();
            return null;
        };
        host.BeforeDeleteDirectory = _ => throw new InvalidOperationException("No caller rollback is needed.");
        var tool = Assert.IsType<Mv>(Mv.TryParse(BuildInvocation("mv", "/src", "/dest")));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, cancellation.Token));

        Assert.Equal("content", await ReadFileAsync(host, "/src/file"));
        Assert.False(await DirectoryExistsAsync(host, "/dest"));
    }
}
