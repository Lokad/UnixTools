using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tree;

namespace Lokad.UnixTools.Tests;

public sealed class DirectorySizeTests
{
    [Theory]
    [InlineData("du", false)]
    [InlineData("du", true)]
    [InlineData("tree", false)]
    [InlineData("tree", true)]
    public async Task ReusesListingSizesAndBoundsFallbackBatches(string command, bool available)
    {
        var host = new MockFileSystem { IncludeListingMetadata = available };
        for (var index = 0; index < 520; index++)
            host.AddFile($"/root/f{index:000}", "x");

        Assert.Equal(0, await CreateTool(command, "/root").ExecuteAsync(host, CancellationToken.None));

        var files = string.Concat(Enumerable.Range(0, 520).Select(index => command == "du"
            ? $"1\t/root/f{index:000}\n" : $"[   1]  f{index:000}\n"));
        Assert.Equal(command == "du" ? files + "520\t/root\n" : "[   0]  /root\n" + files,
            host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(available ? new[] { 1 } : [1, 256, 256, 8],
            host.PathInfoBatches.Select(batch => batch.Paths.Count));
        Assert.All(host.PathInfoBatches, batch => Assert.Equal(FilePathInfoRequest.MetadataWithExactSize, batch.Request));
        Assert.Equal(DirectoryMetadataRequest.Available, Assert.Single(host.DirectoryMetadataRequests));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("du")]
    [InlineData("tree")]
    public async Task ResolvesOnlyMissingSizesAndKeepsMetadataWithSortedEntries(string command)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Directory, Metadata(0)));
        host.EnqueueDirectoryResult(DirectoryListingResult.Success(
            [new("zready", FilePathKind.File), new("alink", FilePathKind.SymbolicLink),
                new("bunknown", FilePathKind.File), new("cmissing", FilePathKind.File),
                new("dgone", FilePathKind.File), new("ezero", FilePathKind.File)],
            [Metadata(7), Metadata(3), Metadata(null), null, null, Metadata(0)]));
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, Metadata(5)));
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, Metadata(2)));
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Missing));
        for (var index = 0; index < 7; index++)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(0, await CreateTool(command, "/root").ExecuteAsync(host, CancellationToken.None));

        var fallback = host.PathInfoRequests.Skip(1).ToArray();
        Assert.Equal(new[] { "/root/bunknown", "/root/cmissing", "/root/dgone" }, fallback.Select(path => path.Path));
        Assert.All(fallback, path => Assert.Equal(FileLinkFollowing.NoFollow, path.LinkFollowing));
        Assert.Equal(command == "du"
            ? "7\t/root/zready\n3\t/root/alink\n5\t/root/bunknown\n2\t/root/cmissing\n0\t/root/dgone\n0\t/root/ezero\n17\t/root\n"
            : "[   0]  /root\n[   3]  alink\n[   5]  bunknown\n[   2]  cmissing\n[   0]  dgone\n[   0]  ezero\n[   7]  zready\n",
            string.Concat(host.Appends.Select(append => Utf8Text.Decode(append.Content))));
    }

    [Theory]
    [InlineData("du", false)]
    [InlineData("du", true)]
    [InlineData("tree", false)]
    [InlineData("tree", true)]
    public async Task StopsBeforeAnotherBatchOrOperandWhenOutputCloses(string command, bool failure)
    {
        var host = new MockFileSystem { IncludeListingMetadata = false };
        for (var index = 0; index < 520; index++)
            host.AddFile($"/root/f{index:000}", "x");
        host.BeforeAppend = (_, bytes, _) =>
        {
            if (!Utf8Text.Decode(bytes).Contains("f000", StringComparison.Ordinal))
                return;
            if (failure)
                host.AppendError = new OperationError("write failed\n");
            else
                host.AppendRemainsOpen = false;
        };

        Assert.Equal(failure ? 1 : 0, await CreateTool(command, "/root", "/unvisited")
            .ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(new[] { 1, 256 }, host.PathInfoBatches.Select(batch => batch.Paths.Count));
        Assert.Equal("/root", Assert.Single(Assert.Single(host.DirectoryListingBatches)).Path);
    }

    [Theory]
    [InlineData("du")]
    [InlineData("tree")]
    public async Task DoesNotResolveFollowingSiblingsBeforeVisitingSubtree(string command)
    {
        var host = new MockFileSystem { IncludeListingMetadata = false };
        host.AddFile("/root/a", "a");
        host.AddFile("/root/b/inside", "x");
        host.AddFile("/root/z", "z");
        host.BeforeAppend = (_, bytes, _) =>
        {
            if (Utf8Text.Decode(bytes).Contains("inside", StringComparison.Ordinal))
                host.AppendRemainsOpen = false;
        };

        Assert.Equal(0, await CreateTool(command, "/root").ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(command == "du" ? new[] { "/root", "/root/a", "/root/b/inside" }
            : ["/root", "/root/a", "/root/b", "/root/b/inside"],
            host.PathInfoBatches.SelectMany(batch => batch.Paths).Select(path => path.Path));
        Assert.Equal(new[] { "/root", "/root/b" },
            host.DirectoryListingBatches.SelectMany(batch => batch).Select(path => path.Path));
    }

    [Fact]
    public async Task TreeFiltersBeforeResolvingSizesAndKeepsDepthAndDirectoryOrdering()
    {
        var host = new MockFileSystem { IncludeListingMetadata = false };
        host.AddFile("/root/.hidden", "hidden");
        host.AddFile("/root/ignored", "ignored");
        host.AddFile("/root/skipped", "skipped");
        host.AddFile("/root/a", "a");
        host.AddFile("/root/z/inside", "inside");

        Assert.Equal(0, await CreateTool("tree", "--dirsfirst", "-L", "1", "-P", "a|ignored", "-I", "ignored", "/root")
            .ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("[   0]  /root\n[   0]  z\n[   1]  a\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(new[] { "/root", "/root/z", "/root/a" },
            host.PathInfoBatches.SelectMany(batch => batch.Paths).Select(path => path.Path));
        Assert.Single(host.DirectoryListingBatches);
    }

    [Theory]
    [InlineData("du")]
    [InlineData("tree")]
    public async Task FallbackDiagnosticsKeepTheirPlaceAmongSuccessfulEntries(string command)
    {
        var host = new MockFileSystem { IncludeListingMetadata = false };
        foreach (var name in new[] { "a", "bad", "z" })
            host.AddFile($"/root/{name}", "x");
        host.BeforeGetPathInfo = path =>
        {
            if (path.Path == "/root/bad")
                throw new PermissionDeniedException("denied");
        };
        var invocation = new CommandInvocation(command,
            (command == "du" ? new[] { "-a", "/root" } : ["-ih", "--noreport", "/root"]).Select(ShellValue.FromText).ToArray(),
            ShellPath.Root, [], null, FileDescriptor.StdOut, FileDescriptor.StdOut);
        var tool = Assert.IsAssignableFrom<IShellTool>(command == "du" ? Du.TryParse(invocation) : Tools.Tree.TryParse(invocation));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(command == "du"
            ? "1\t/root/a\ndu: /root/bad: denied\n1\t/root/z\n"
            : "[   0]  /root\n[   1]  a\ntree: /root/bad: denied\n[   1]  z\n", host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("du", false)]
    [InlineData("du", true)]
    [InlineData("tree", false)]
    [InlineData("tree", true)]
    public async Task CancellationStopsBeforeAnotherBatchOrOperand(string command, bool available)
    {
        using var cancellation = new CancellationTokenSource();
        var host = new MockFileSystem { IncludeListingMetadata = available };
        for (var index = 0; index < 520; index++)
            host.AddFile($"/root/f{index:000}", "x");
        host.BeforeAppend = (_, bytes, _) =>
        {
            if (Utf8Text.Decode(bytes).Contains("f000", StringComparison.Ordinal))
                cancellation.Cancel();
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateTool(command, "/root", "/unvisited")
            .ExecuteAsync(host, cancellation.Token));

        Assert.Equal(available ? new[] { 1 } : [1, 256], host.PathInfoBatches.Select(batch => batch.Paths.Count));
        Assert.Equal("/root", Assert.Single(Assert.Single(host.DirectoryListingBatches)).Path);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TreeWithoutSizesDoesNotRequestMetadata(bool directoriesOnly)
    {
        var host = new MockFileSystem();
        host.AddFile("/root/a", "a");
        host.AddFile("/root/z/inside", "inside");
        var invocation = new CommandInvocation("tree",
            (directoriesOnly ? new[] { "-d", "/root" } : ["/root"]).Select(ShellValue.FromText).ToArray(),
            ShellPath.Root, [], null, null, null);
        var tool = Assert.IsType<Tools.Tree>(Tools.Tree.TryParse(invocation));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(FilePathInfoRequest.KindOnly, Assert.Single(host.PathInfoBatches).Request);
        Assert.All(host.DirectoryMetadataRequests, request => Assert.Equal(DirectoryMetadataRequest.None, request));
        Assert.Equal(directoriesOnly ? "/root\n└── z\n\n2 directories\n" : "/root\n├── a\n└── z\n    └── inside\n\n2 directories, 2 files\n", host.GetOutput(FileDescriptor.StdOut));
    }

    private static IShellTool CreateTool(string command, params string[] arguments)
    {
        var invocation = new CommandInvocation(command,
            (command == "du" ? new[] { "-a" } : ["-ih", "--noreport"]).Concat(arguments).Select(ShellValue.FromText).ToArray(),
            ShellPath.Root, [], null, null, null);
        return Assert.IsAssignableFrom<IShellTool>(command == "du" ? Du.TryParse(invocation) : Tools.Tree.TryParse(invocation));
    }

    private static FileMetadata Metadata(long? size) => new(size, DateTimeOffset.UnixEpoch,
        FileAccessRights.Read | FileAccessRights.Write | FileAccessRights.Execute, null, null, null, null, null);
}
