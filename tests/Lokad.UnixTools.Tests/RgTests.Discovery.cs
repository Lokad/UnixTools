using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools.Rg;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    [Theory]
    [InlineData(0, "one\n", "-d0")]
    [InlineData(1, "one\nd/top\n", "--max-depth=1")]
    [InlineData(1, "one\nd/top\n", "-d2", "--maxdepth", "1")]
    [InlineData(2, "one\nd/sub/file\nd/top\n", "-d0", "-d2")]
    public async Task Rg_DepthLimitPrecedesListing(int listings, string expected, params string[] options)
    {
        var host = new MockFileSystem();
        host.AddFile("/one", "");
        host.AddFile("/d/top", "");
        host.AddFile("/d/sub/file", "");
        host.AddFile("/d/sub/nested/another", "");
        var visited = new List<string>();
        host.BeforeListDirectory = path => visited.Add(path.Path);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            ["--files", .. options, "one", "d"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(new[] { "/d", "/d/sub" }.Take(listings), visited);
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("--sortr=path", "cba")]
    [InlineData("--sort=path", "cab")]
    [InlineData("--sort=path --sortr=path", "cba")]
    [InlineData("--sortr=path --sort=path", "cab")]
    [InlineData("--sortr=path --sortr=path", "cba")]
    [InlineData("--sortr=path --sort=path --sortr=path", "cba")]
    public async Task ReversePathSortAlsoOrdersExplicitOperands(string flags, string expected)
    {
        var host = new MockFileSystem();
        foreach (var name in "abc")
            host.AddFile("/" + name, "a\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            [.. flags.Split(' '), "a", "c", "a", "b"])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(string.Concat(expected.Select(name => $"{name}:a\n")), host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task ReverseListingKeepsDuplicateRootsAndTraversesSortedSiblings()
    {
        var host = new MockFileSystem();
        foreach (var name in new[] { "a", "d/b", "d/c", "z" })
            host.AddFile("/" + name, "a\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            "--files", "--sortr", "path", "a", "d", "z", "a")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("z\nd/c\nd/b\na\na\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(false, "--sort=path")]
    [InlineData(false, "--sortr", "path", "--sort-files")]
    [InlineData(true, "--sort=path", "--sortr=path")]
    public async Task Rg_SortsSiblingsByUtf8BytesKeepingOperandAndTraversalOrder(bool reverse, params string[] options)
    {
        var host = new MockFileSystem();
        string[] names = ["d/a/x", "d/a!", "d/\ue000", "d/😀"];
        foreach (var name in names.Append("z"))
            host.AddFile("/" + name, "hit\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            [.. options, "-F", "hit", "z", "d"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        var ordered = reverse ? names.Reverse() : names;
        Assert.Equal(string.Concat(ordered.Prepend("z").Select(name => name + ":hit\n")), host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(true, "cba", "--sort=modified")]
    [InlineData(true, "abc", "--sort=modified", "--sortr=modified")]
    [InlineData(true, "abc", "--sort=modified", "--sort=path")]
    [InlineData(false, "abc", "--sort=modified")]
    public async Task ModifiedOrderUsesListingTimesWithoutReopeningFiles(
        bool metadata, string order, params string[] options)
    {
        var host = new MockFileSystem { IncludeListingMetadata = metadata };
        foreach (var name in "abc")
            host.AddFile("/d/sub/" + name, name.ToString(), DateTimeOffset.UnixEpoch.AddDays('c' - name));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            ["--files", .. options, "d"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(string.Concat(order.Select(name => $"d/sub/{name}\n")), host.GetOutput(FileDescriptor.StdOut));
        Assert.All(host.DirectoryMetadataRequests, request => Assert.Equal(
            options[^1] == "--sort=path" ? DirectoryMetadataRequest.None : DirectoryMetadataRequest.Available, request));
        Assert.Equal(0, host.ReadCallCount);
    }

    [Theory]
    [InlineData(FilePathKind.Other, false, false)]
    [InlineData(FilePathKind.Other, false, true)]
    [InlineData(FilePathKind.Other, true, false)]
    [InlineData(FilePathKind.Other, true, true)]
    [InlineData(FilePathKind.BlockDevice, false, false)]
    [InlineData(FilePathKind.CharacterDevice, false, false)]
    [InlineData(FilePathKind.Fifo, true, false)]
    [InlineData(FilePathKind.Socket, true, false)]
    public async Task Rg_RejectsExplicitSpecialFilesWithoutOpeningOrTraversingThem(
        FilePathKind kind, bool listFiles, bool silent)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(kind));
        if (!silent)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var arguments = new List<string> { listFiles ? "--files" : "match", "/special" };
        if (silent)
            arguments.Insert(0, "--no-messages");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", arguments.ToArray())));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.DirectoryListingRequests);
        if (silent)
            Assert.Empty(host.Appends);
        else
        {
            var error = Assert.Single(host.Appends);
            Assert.Equal(FileDescriptor.StdErr, error.Descriptor);
            Assert.Equal("rg: /special: Not a regular file\n", Utf8Text.Decode(error.Content));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rg_SkipsSpecialDirectoryEntriesAndPreservesRegularFiles(bool listFiles)
    {
        var files = new MockFileSystem();
        files.AddFile("/dir/regular", "match\n");
        var host = new TestOperationVisitor([]) { RecordAppends = true, FileHost = files };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        host.EnqueueDirectoryEntries([
            new DirectoryEntry("special", FilePathKind.Other),
            new DirectoryEntry("block", FilePathKind.BlockDevice),
            new DirectoryEntry("character", FilePathKind.CharacterDevice),
            new DirectoryEntry("fifo", FilePathKind.Fifo),
            new DirectoryEntry("socket", FilePathKind.Socket),
            new DirectoryEntry("directory-link", FilePathKind.SymbolicLink),
            new DirectoryEntry("dangling", FilePathKind.SymbolicLink),
            new DirectoryEntry("regular", FilePathKind.File)]);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", listFiles ? "--files" : "match", "/dir")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal([new FilePathLookup(new ShellPath("/dir"), FileLinkFollowing.Follow)], host.DirectoryListingRequests);
        Assert.Equal(listFiles ? "/dir/regular\n" : "/dir/regular:match\n",
            Utf8Text.Decode(Assert.Single(host.Appends).Content));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Rg_DirectoryListingFailurePreservesSiblingOutputAndErrorStatus(bool listFiles, bool silent)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/dir/failed");
        fileSystem.AddFile("/dir/good.txt", "match\n");
        fileSystem.BeforeListDirectory = path =>
        {
            if (path.Path == "/dir/failed")
                fileSystem.AddFile("/dir/failed", "replacement");
        };
        var arguments = new List<string> { listFiles ? "--files" : "match", "/dir" };
        if (silent)
            arguments.Insert(0, "--no-messages");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", arguments.ToArray())));

        Assert.Equal(2, await tool.ExecuteAsync(fileSystem, CancellationToken.None));

        Assert.Equal(listFiles ? "/dir/good.txt\n" : "/dir/good.txt:match\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(silent ? "" : "rg: /dir/failed: Not a directory\n", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_FileListingUsesHostMetadataForFilesAbsentFromTheTree()
    {
        await using var fileSystem = new RgTestHost();
        var host = new TestOperationVisitor([]) { RecordAppends = true, FileHost = fileSystem.Host };
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, default));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--files", "host.txt")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(["/host.txt"], host.PathInfoRequests.Select(path => path.Path));
        Assert.Empty(host.DirectoryListingRequests);
        AssertOutput(host, "host.txt\n");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rg_HostMissingMetadataOverridesFilesInTheTree(bool listFiles)
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/file.txt", "match\n");
        var host = new TestOperationVisitor([]) { RecordAppends = true, FileHost = fileSystem.Host };
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Missing, default));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", listFiles ? "--files" : "match", "file.txt")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(["/file.txt"], host.PathInfoRequests.Select(path => path.Path));
        Assert.Empty(host.DirectoryListingRequests);
        var error = Assert.Single(host.Appends);
        Assert.Equal(FileDescriptor.StdErr, error.Descriptor);
        Assert.Equal("rg: file.txt: No such file or directory\n", Utf8Text.Decode(error.Content));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Rg_UsesHostDirectoryEntriesWithExistingOrderAndFilters(bool listFiles, bool includeHidden)
    {
        await using var fileSystem = new RgTestHost();
        foreach (var path in new[] { "z.txt", "nested/b.txt", "a.txt", ".hidden.txt", ".hidden/c.txt", "skip.log", "omitted.txt" })
            await fileSystem.AddFileAsync("/docs/" + path, "match\n");
        var host = new TestOperationVisitor([]) { RecordAppends = true, FileHost = fileSystem.Host };
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Directory, default));
        host.EnqueueDirectoryEntries([
            new DirectoryEntry("z.txt", FilePathKind.File),
            new DirectoryEntry("nested", FilePathKind.Directory),
            new DirectoryEntry("a.txt", FilePathKind.File),
            new DirectoryEntry(".hidden.txt", FilePathKind.File),
            new DirectoryEntry(".hidden", FilePathKind.Directory),
            new DirectoryEntry("skip.log", FilePathKind.File)]);
        host.EnqueueDirectoryEntries([new DirectoryEntry("b.txt", FilePathKind.File)]);
        if (includeHidden)
            host.EnqueueDirectoryEntries([new DirectoryEntry("c.txt", FilePathKind.File)]);
        string[] expectedPaths = includeHidden
            ? ["docs/z.txt", "docs/nested/b.txt", "docs/a.txt", "docs/.hidden.txt", "docs/.hidden/c.txt"]
            // A positive glob explicitly selects a matching hidden file, but not its hidden parent.
            : ["docs/z.txt", "docs/nested/b.txt", "docs/a.txt", "docs/.hidden.txt"];
        foreach (var _ in expectedPaths)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        string[] args = includeHidden
            ? ["--hidden", "-g", "*.txt", listFiles ? "--files" : "match", "docs"]
            : ["-g", "*.txt", listFiles ? "--files" : "match", "docs"];
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", args)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(["/docs"], host.PathInfoRequests.Select(path => path.Path));
        ShellPath[] expectedDirectories = includeHidden
            ? [new("/docs"), new("/docs/nested"), new("/docs/.hidden")]
            : [new("/docs"), new("/docs/nested")];
        Assert.Equal(expectedDirectories.Select(path => new FilePathLookup(path, FileLinkFollowing.Follow)), host.DirectoryListingRequests);
        Assert.All(host.Appends, append => Assert.Equal(FileDescriptor.StdOut, append.Descriptor));
        Assert.Equal(
            string.Concat(expectedPaths.Select(path => path + (listFiles ? "\n" : ":match\n"))),
            string.Concat(host.Appends.Select(append => Utf8Text.Decode(append.Content))));
    }

    [Fact]
    public async Task Rg_HostDiscoveryStopsAtTheSearchFileLimitBeforeLaterDirectories()
    {
        await using var fileSystem = new RgTestHost();
        for (var index = 0; index < SearchTestTools.FileLimit + 1; index++)
            await fileSystem.AddFileAsync($"/{index}.txt", "");
        var host = new TestOperationVisitor([]) { RecordAppends = true, FileHost = fileSystem.Host };
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Directory, default));
        host.EnqueueDirectoryEntries([
            .. Enumerable.Range(0, SearchTestTools.FileLimit + 1).Select(index => new DirectoryEntry($"{index}.txt", FilePathKind.File)),
            new DirectoryEntry("later", FilePathKind.Directory)]);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "match", "/")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(["/"], host.PathInfoRequests.Select(path => path.Path));
        Assert.Equal([new FilePathLookup(ShellPath.Root, FileLinkFollowing.Follow)], host.DirectoryListingRequests);
        var error = Assert.Single(host.Appends);
        Assert.Equal(FileDescriptor.StdErr, error.Descriptor);
        Assert.Equal($"rg: this search would open and read over {SearchTestTools.FileLimit} files\n", Utf8Text.Decode(error.Content));
    }
}
