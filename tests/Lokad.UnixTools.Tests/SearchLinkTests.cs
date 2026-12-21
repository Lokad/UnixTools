using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class SearchLinkTests
{
    [Theory]
    [InlineData("grep", false, "-r")]
    [InlineData("grep", true, "-Rr")]
    [InlineData("grep", true, "--dereference-recursive")]
    [InlineData("rg", false)]
    [InlineData("rg", false, "-LL", "--no-follow")]
    [InlineData("rg", true, "--no-follow", "--follow", "-d1")]
    public async Task OnlyRequestedLinksProvideFileSnapshots(string command, bool follow, params string[] options)
    {
        var files = new MockFileSystem();
        files.AddFile("/D/link", "hit\n");
        var host = CreateHost(files, "link");
        if (follow)
            host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));

        var status = await RunAsync(host, command, options);
        Assert.Equal(follow ? 0 : 1, status);
        Assert.Equal(follow ? "D/link:hit\n" : "", files.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(files.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(follow ? 2 : 1, host.ResolutionBatches.Count);
        Assert.All(host.PathInfoRequests, lookup => Assert.Equal(FileLinkFollowing.Follow, lookup.LinkFollowing));
        Assert.Equal(0, files.OpenFileCount);
    }

    [Theory]
    [InlineData("grep", "-R", 1, "warning: recursive directory loop")]
    [InlineData("grep", "-sR", 1, "")]
    [InlineData("rg", "-L", 2, "File system loop found")]
    public async Task AncestorLoopIsDiagnosedBeforeRelisting(string command, string option, int status, string warning)
    {
        var files = new MockFileSystem();
        var host = CreateHost(files, "loop");
        host.EnqueuePathInfo(Directory(host, 1));

        Assert.Equal(status, await RunAsync(host, command, option));
        Assert.Single(host.DirectoryListingRequests);
        Assert.Empty(files.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal(warning.Length == 0 ? "" : $"{command}: D/loop: {warning}\n", files.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("grep", "-R")]
    [InlineData("rg", "-L")]
    public async Task SiblingsCanVisitTheSameTarget(string command, string option)
    {
        var files = new MockFileSystem();
        var host = CreateHost(files, "a", "b");
        foreach (var name in new[] { "a", "b" })
        {
            host.EnqueuePathInfo(Directory(host, 2));
            host.EnqueueDirectoryEntries([new DirectoryEntry("x", FilePathKind.File)]);
            files.AddFile($"/D/{name}/x", "hit\n");
        }

        Assert.Equal(0, await RunAsync(host, command, option));
        Assert.Equal("D/a/x:hit\nD/b/x:hit\n", files.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(files.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, files.OpenFileCount);
    }

    [Theory]
    [InlineData("grep", "-R")]
    [InlineData("rg", "-L")]
    public async Task DanglingChildIsAnInputError(string command, string option)
    {
        var files = new MockFileSystem();
        var host = CreateHost(files, "broken");
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Missing));

        Assert.Equal(2, await RunAsync(host, command, option));
        Assert.Equal($"{command}: D/broken: No such file or directory\n", files.GetOutput(FileDescriptor.StdErr));
        Assert.Single(host.DirectoryListingRequests);
    }

    [Fact]
    public async Task SortedDirectoriesReuseMetadataFromTheOriginalListing()
    {
        var files = new MockFileSystem();
        var host = new TestOperationVisitor([]) { FileHost = files };
        host.EnqueuePathInfo(Directory(host, 1));
        host.EnqueueDirectoryResult(DirectoryListingResult.Success(
            [new DirectoryEntry("z", FilePathKind.Directory), new DirectoryEntry("a", FilePathKind.Directory)],
            [Directory(host, 3).Metadata, Directory(host, 2).Metadata]));
        host.EnqueueDirectoryEntries([new DirectoryEntry("self", FilePathKind.SymbolicLink)]);
        host.EnqueuePathInfo(Directory(host, 2));
        host.EnqueueDirectoryEntries([]);

        Assert.Equal(2, await RunAsync(host, "rg", "-L", "--sort=path"));
        Assert.Equal("rg: D/a/self: File system loop found\n", files.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(["/D", "/D/a/self"], host.PathInfoRequests.Select(lookup => lookup.Path));
        Assert.Equal(["/D", "/D/a", "/D/z"], host.DirectoryListingRequests.Select(lookup => lookup.Path));
    }

    private static TestOperationVisitor CreateHost(MockFileSystem files, params string[] links)
    {
        var host = new TestOperationVisitor([]) { FileHost = files };
        host.EnqueuePathInfo(Directory(host, 1));
        // Bound repeated lookups even when a regression leaves the iterator on a missing link.
        files.BeforeGetPathInfo = _ => Assert.InRange(host.ResolutionBatches.Count, 0, 1 + 2 * links.Length);
        host.EnqueueDirectoryEntries(links.Select(name => new DirectoryEntry(name, FilePathKind.SymbolicLink)).ToArray());
        return host;
    }

    private static FilePathInfo Directory(IShellHost host, int id) =>
        new(FilePathKind.Directory, new FileMetadata(0, DateTimeOffset.UnixEpoch, FileAccessRights.Read,
            null, null, null, null, new FileIdentity(host, id)));

    private static Task<int> RunAsync(IShellHost host, string command, params string[] options)
    {
        var invocation = BuildInvocation(command, [.. options, "-F", "hit", "D"]);
        var tool = command == "grep" ? SearchTestTools.ParseGrep(invocation) : SearchTestTools.ParseRg(invocation);
        return Assert.IsAssignableFrom<IShellTool>(tool).ExecuteAsync(host, CancellationToken.None);
    }
}
