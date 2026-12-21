using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed class FileTraversalTests
{
    [Fact]
    public async Task ListingFailureReportsTheHostErrorAndContinuesWithSiblings()
    {
        var host = new TestOperationVisitor([]);
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Directory, default));
        host.EnqueueDirectoryEntries([new DirectoryEntry("failed", FilePathKind.Directory), new DirectoryEntry("good", FilePathKind.File)]);
        var failure = new OperationError("Permission denied\n");
        host.EnqueueDirectoryResult(DirectoryListingResult.Failure(failure));
        var files = new List<string>();
        var errors = new List<(string Path, OperationError Error)>();
        var traversal = new FileTraversal([], [], FileTraversal.DirectoryMode.Recurse);

        var completed = await traversal.TraverseAsync(host, PathResolution.ResolveArgument("/root", ShellPath.Root), (path, _) =>
        {
            files.Add(path.Absolute.Path);
            return Task.FromResult(true);
        }, (path, error) =>
        {
            errors.Add((path.Absolute.Path, error));
            return Task.FromResult(true);
        }, static () => Task.FromResult(true), CancellationToken.None);

        Assert.True(completed);
        Assert.Equal(["/root/good"], files);
        Assert.Equal([("/root/failed", failure)], errors);
    }

    [Fact]
    public async Task StopsBeforeListingLaterDirectories()
    {
        var host = new TestOperationVisitor([]);
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Directory, default));
        host.EnqueueDirectoryEntries([new DirectoryEntry("hit", FilePathKind.File), new DirectoryEntry("later", FilePathKind.Directory)]);
        var files = new List<string>();
        var traversal = new FileTraversal([], [], FileTraversal.DirectoryMode.Recurse);

        var completed = await traversal.TraverseAsync(host, PathResolution.ResolveArgument("/root", ShellPath.Root), (path, _) =>
        {
            files.Add(path.Absolute.Path);
            return Task.FromResult(false);
        }, null, static () => Task.FromResult(true), CancellationToken.None);

        Assert.False(completed);
        Assert.Equal(["/root/hit"], files);
    }

    [Fact]
    public async Task NestedStopSkipsRemainingSiblingsAtEveryLevel()
    {
        var host = new TestOperationVisitor([]);
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Directory, default));
        host.EnqueueDirectoryEntries([new DirectoryEntry("nested", FilePathKind.Directory), new DirectoryEntry("later", FilePathKind.File)]);
        host.EnqueueDirectoryEntries([new DirectoryEntry("hit", FilePathKind.File), new DirectoryEntry("later", FilePathKind.File)]);
        var files = new List<string>();
        var traversal = new FileTraversal([], [], FileTraversal.DirectoryMode.Recurse);

        var completed = await traversal.TraverseAsync(host, PathResolution.ResolveArgument("/root", ShellPath.Root), (path, _) =>
        {
            files.Add(path.Absolute.Path);
            return Task.FromResult(false);
        }, null, static () => Task.FromResult(true), CancellationToken.None);

        Assert.False(completed);
        Assert.Equal(["/root/nested/hit"], files);
    }

    [Fact]
    public async Task DirectoryAndFileFiltersRemainIndependent()
    {
        var host = new TestOperationVisitor([]);
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Directory, default));
        host.EnqueueDirectoryEntries([
            new DirectoryEntry("excluded", FilePathKind.Directory), new DirectoryEntry("included", FilePathKind.Directory),
            new DirectoryEntry("skip.txt", FilePathKind.File), new DirectoryEntry("plain.bin", FilePathKind.File)]);
        host.EnqueueDirectoryEntries([new DirectoryEntry("keep.txt", FilePathKind.File), new DirectoryEntry("skip.txt", FilePathKind.File)]);
        var files = new List<string>();
        var traversal = new FileTraversal(
            [new("*.txt"u8.ToArray(), Include: true), new("skip.*"u8.ToArray(), Include: false)],
            ["excluded"], FileTraversal.DirectoryMode.Recurse);

        var completed = await traversal.TraverseAsync(host, PathResolution.ResolveArgument("/root", ShellPath.Root), (path, _) =>
        {
            files.Add(path.Absolute.Path);
            return Task.FromResult(true);
        }, null, static () => Task.FromResult(true), CancellationToken.None);

        Assert.True(completed);
        Assert.Equal(["/root/included/keep.txt"], files);
    }

    [Theory]
    [InlineData(FilePathKind.Missing, "No such file or directory\n")]
    [InlineData(FilePathKind.Directory, "Is a directory\n")]
    public async Task RootErrorsRemainReported(FilePathKind kind, string expectedError)
    {
        var host = new TestOperationVisitor([]);
        host.EnqueuePathInfo(new FilePathInfo(kind, default));
        var errors = new List<(string Path, string Message)>();
        var traversal = new FileTraversal([], [], FileTraversal.DirectoryMode.Read);

        var completed = await traversal.TraverseAsync(host, PathResolution.ResolveArgument("/root", ShellPath.Root),
            (_, _) => throw new InvalidOperationException("No file should be visited."),
            (path, error) =>
            {
                errors.Add((path.Absolute.Path, error.Message));
                return Task.FromResult(true);
            }, static () => Task.FromResult(true), CancellationToken.None);

        Assert.True(completed);
        Assert.Equal([("/root", expectedError)], errors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RootFileReturnsConsumerDecision(bool keepGoing)
    {
        var host = new TestOperationVisitor([]);
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, default));
        var traversal = new FileTraversal([], [], FileTraversal.DirectoryMode.Read);

        var completed = await traversal.TraverseAsync(host, PathResolution.ResolveArgument("/file", ShellPath.Root),
            (_, _) => Task.FromResult(keepGoing), null, static () => Task.FromResult(true), CancellationToken.None);

        Assert.Equal(keepGoing, completed);
    }

    [Fact]
    public async Task CallerCancellationStillPropagates()
    {
        var host = new TestOperationVisitor([]);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var traversal = new FileTraversal([], [], FileTraversal.DirectoryMode.Recurse);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => traversal.TraverseAsync(
            host, PathResolution.ResolveArgument("/root", ShellPath.Root), (_, _) => Task.FromResult(true), null, static () => Task.FromResult(true), cancellation.Token));
    }
}
