using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class IncompleteListingTests
{
    private static readonly OperationError Denied = new("provider: some names unavailable\n")
        { Kind = OperationErrorKind.PermissionDenied };

    [Fact]
    public void EmptySubsetIsDistinctFromAnEmptyDirectoryAndFromFailure()
    {
        var complete = default(DirectoryListingResult);
        Assert.True(complete.IsComplete);
        Assert.True(complete.HasListing);
        Assert.Empty(complete.Entries);

        var subset = DirectoryListingResult.Incomplete([], Denied);
        Assert.False(subset.IsComplete);
        Assert.True(subset.HasListing);
        Assert.Empty(subset.Entries);
        Assert.Null(subset.Metadata);
        Assert.Equal(Denied, subset.Error);

        var failed = DirectoryListingResult.Failure(Denied);
        Assert.False(failed.IsComplete);
        Assert.False(failed.HasListing);
        Assert.Throws<InvalidOperationException>(() => failed.Entries);
        Assert.Throws<InvalidOperationException>(() => failed.Metadata);
        Assert.Throws<ArgumentException>(() => DirectoryListingResult.Incomplete([], [null], Denied));
    }

    [Fact]
    public async Task PartialResultsPreserveMetadataSnapshotsAndBatchPositions()
    {
        var host = CreateHost();
        host.AddFile("/src/one.txt", "hit\n");
        host.AddDirectory("/ok");

        var results = await host.ListDirectoriesAsync([Lookup("/ok"), Lookup("/src"), Lookup("/missing"), Lookup("/src")],
            DirectoryMetadataRequest.Available, DirectorySnapshotRequest.CaptureAvailable,
            DirectoryAccessPattern.RecursiveTraversal, CancellationToken.None);

        Assert.Equal(4, results.Count);
        Assert.True(results[0].IsComplete);
        Assert.False(results[2].HasListing);
        foreach (var listing in new[] { results[1], results[3] })
        {
            Assert.Equal(Denied, listing.Error);
            Assert.True(listing.HasListing);
            var child = Assert.Single(listing.Entries);
            Assert.Equal("one.txt", child.Name);
            Assert.Equal(4L, child.Snapshot?.Size);
            Assert.NotNull(listing.Metadata);
            Assert.Equal(4L, Assert.Single(listing.Metadata)?.Size);
        }
    }

    [Fact]
    public async Task BashAdapterDoesNotPresentAPartialListingAsComplete()
    {
        var host = CreateHost();
        host.AddFile("/src/one.txt", "hit\n");
        var path = new Bash.Files.FilePathLookup(new Bash.ShellPath("/src"), Bash.Files.FileLinkFollowing.Follow);

        var results = await host.ForBash().ListDirectoriesAsync([path], Bash.DirectoryMetadataRequest.None,
            Bash.DirectorySnapshotRequest.None, Bash.DirectoryAccessPattern.SingleDirectory, CancellationToken.None);

        Assert.Equal(Denied.Message, Assert.Single(results).Error?.Message);
    }

    [Theory]
    [InlineData("find /src -name *.txt", "/src/one.txt\n")]
    [InlineData("ls /src", "one.txt\n")]
    [InlineData("tree /src", "/src\n└── one.txt\n\n1 directory, 1 file\n")]
    [InlineData("grep -rF hit /src", "/src/one.txt:hit\n")]
    [InlineData("rg -F hit /src", "/src/one.txt:hit\n")]
    [InlineData("rg --files /src", "/src/one.txt\n")]
    public async Task ReportsKnownEntriesAndTheEnumerationError(string command, string expected)
    {
        var host = CreateHost();
        host.AddFile("/src/one.txt", "hit\n");

        Assert.NotEqual(0, await RunAsync(host, command));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal($"{command.Split(' ')[0]}: /src: {Denied.Message}", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("grep -rsF hit /src")]
    [InlineData("rg --no-messages -F hit /src")]
    public async Task SilentSearchStillReportsFailureThroughItsStatus(string command)
    {
        var host = CreateHost();
        host.AddFile("/src/one.txt", "hit\n");

        Assert.Equal(2, await RunAsync(host, command));
        Assert.Equal("/src/one.txt:hit\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-empty")]
    [InlineData("! -empty")]
    [InlineData("-empty -o -print")]
    public async Task EmptyPredicateCannotInferEitherAnswerFromZeroKnownChildren(string terms)
    {
        var host = CreateHost();

        Assert.Equal(1, await RunAsync(host, $"find /src -type d {terms}"));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal($"find: /src: {Denied.Message}", host.GetOutput(FileDescriptor.StdErr));
        Assert.Single(host.DirectoryListingBatches);
    }

    [Fact]
    public async Task OneKnownChildDisprovesEmptinessWithoutRequiringTraversal()
    {
        var host = CreateHost();
        host.AddFile("/src/one.txt", "hit\n");

        Assert.Equal(0, await RunAsync(host, "find /src -maxdepth 0 -type d ! -empty"));
        Assert.Equal("/src\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("cp -R /src /dst")]
    [InlineData("rm -rf /src")]
    [InlineData("find /src -delete")]
    [InlineData("du -s /src")]
    [InlineData("tar -cf /out.tar /src")]
    [InlineData("zip -r /out.zip /src")]
    public async Task OperationsRequiringAllChildrenRejectTheSubset(string command)
    {
        var host = CreateHost();
        host.AddFile("/src/one.txt", "hit\n");

        Assert.NotEqual(0, await RunAsync(host, command));
        Assert.Contains(Denied.Message, host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.True(host.FileExists("/src/one.txt"));
        Assert.Equal(FilePathKind.Missing, await host.GetPathKindAsync(Lookup("/dst"), CancellationToken.None));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("find / -name *.txt")]
    [InlineData("rg --files /")]
    public async Task KnownDescendantsAndLaterSiblingsAreStillVisited(string command)
    {
        var host = CreateHost();
        host.AddFile("/src/sub/one.txt", "hit\n");
        host.AddFile("/z/two.txt", "hit\n");

        Assert.NotEqual(0, await RunAsync(host, command));
        Assert.Equal("/src/sub/one.txt\n/z/two.txt\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal($"{command.Split(' ')[0]}: /src: {Denied.Message}", host.GetOutput(FileDescriptor.StdErr));
    }

    private static MockFileSystem CreateHost()
    {
        var host = new MockFileSystem { IncompleteListing = path => path.Path == "/src" ? Denied : null };
        host.AddDirectory("/src");
        return host;
    }

    private static FilePathLookup Lookup(string path) => new(new ShellPath(path), FileLinkFollowing.Follow);

    private static Task<int> RunAsync(IShellHost host, string command)
    {
        var words = command.Split(' ');
        var invocation = new CommandInvocation(words[0], words.Skip(1).Select(ShellValue.FromText).ToArray(),
            ShellPath.Root, [], FileDescriptor.StdIn, FileDescriptor.StdOut, FileDescriptor.StdErr);
        return UnixToolRegistry.All.Factories[words[0]](invocation).ExecuteAsync(host, CancellationToken.None);
    }
}
