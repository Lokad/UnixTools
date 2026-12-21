using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Tree;

namespace Lokad.UnixTools.Tests;

public sealed partial class LsTests
{
    [Theory]
    [InlineData("-l", FilePathInfoRequest.MetadataWithExactSize, false)]
    [InlineData("-S", FilePathInfoRequest.MetadataWithExactSize, false)]
    [InlineData("-t", FilePathInfoRequest.Metadata, false)]
    [InlineData("-l", FilePathInfoRequest.MetadataWithExactSize, true)]
    [InlineData("-S", FilePathInfoRequest.MetadataWithExactSize, true)]
    [InlineData("-t", FilePathInfoRequest.Metadata, true)]
    public async Task LsReusesAvailableMetadataAndBatchesFallbacks(
        string option, FilePathInfoRequest request, bool available)
    {
        var host = new MockFileSystem { IncludeListingMetadata = available };
        for (var i = 0; i < 520; i++)
            host.AddFile($"/root/f{i:000}", new string('x', i + 1), DateTimeOffset.UnixEpoch.AddSeconds(i));
        host.AddFile("/root/.hidden", "hidden");
        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", option, "/root")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        var indices = option == "-l" ? Enumerable.Range(0, 520) : Enumerable.Range(0, 520).Reverse();
        Assert.Equal(string.Concat(indices.Select(i => option == "-l" ? $"-rwxrwxrwx {i + 1} f{i:000}\n" : $"f{i:000}\n")),
            host.GetOutput(FileDescriptor.StdOut));
        var batches = host.PathInfoBatches.Where(batch => batch.Paths.Count > 1).ToArray();
        Assert.Equal(available ? [] : new[] { 256, 256, 8 }, batches.Select(batch => batch.Paths.Count));
        if (available)
            Assert.Equal("/root", Assert.Single(Assert.Single(host.PathInfoBatches).Paths).Path);
        Assert.Equal(DirectoryMetadataRequest.Available, Assert.Single(host.DirectoryMetadataRequests));
        Assert.All(batches, batch => Assert.Equal(request, batch.Request));
        Assert.DoesNotContain(host.PathInfoBatches.SelectMany(batch => batch.Paths), path => path.Path == "/root/.hidden");
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-t")]
    [InlineData("-l")]
    [InlineData("-S")]
    public async Task LsResolvesOnlyMissingMetadataAndRequiredSizes(string option)
    {
        var needsSize = option != "-t";
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Directory, default));
        host.EnqueueDirectoryResult(DirectoryListingResult.Success(
            [new("ready", FilePathKind.File), new("unknown", FilePathKind.File),
                new("missing", FilePathKind.File), new(".hidden", FilePathKind.File), new("link", FilePathKind.SymbolicLink)],
            [Metadata(7, 7), Metadata(null, 5), null, null, Metadata(3, 3)]));
        if (needsSize)
            host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, Metadata(5, 5)));
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, Metadata(2, 2)));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", option, "/root")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        var fallback = host.PathInfoRequests.Skip(1).ToArray();
        Assert.Equal(needsSize ? new[] { "/root/unknown", "/root/missing" } : ["/root/missing"],
            fallback.Select(path => path.Path));
        Assert.All(fallback, path => Assert.Equal(FileLinkFollowing.NoFollow, path.LinkFollowing));
        Assert.Equal(option == "-l"
            ? "lrwxrwxrwx 3 link\n-rwxrwxrwx 2 missing\n-rwxrwxrwx 7 ready\n-rwxrwxrwx 5 unknown\n"
            : "ready\nunknown\nlink\nmissing\n", Utf8Text.Decode(Assert.Single(host.Appends).Content));

        static FileMetadata Metadata(long? size, int seconds) =>
            new(size, DateTimeOffset.UnixEpoch.AddSeconds(seconds),
                FileAccessRights.Read | FileAccessRights.Write | FileAccessRights.Execute,
                null, null, FileSpecialModeBits.None, null, null);
    }

    [Fact]
    public async Task LsReportsMetadataFailureAndKeepsSuccessfulSiblings()
    {
        var host = new MockFileSystem { IncludeListingMetadata = false };
        host.AddFile("/root/a", "a");
        host.AddFile("/root/bad", "bad");
        host.AddFile("/root/z", "zz");
        host.BeforeGetPathInfo = path =>
        {
            if (path.Path == "/root/bad")
                throw new PermissionDeniedException("denied");
        };
        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", "-l", "/root")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("-rwxrwxrwx 1 a\n-rwxrwxrwx 2 z\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("ls: /root/bad: denied\n", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task LsStopsChildMetadataRequestsWhenOutputCloses(bool appendFailed, bool afterEntries)
    {
        var host = new TestOperationVisitor([]);
        var directory = new FilePathInfo(FilePathKind.Directory,
            new FileMetadata(0, DateTimeOffset.UnixEpoch, FileAccessRights.Read | FileAccessRights.Write | FileAccessRights.Execute, null, null, specialModeBits: null, ownershipMatch: null, identity: null));
        host.EnqueuePathInfo(directory);
        host.EnqueuePathInfo(directory);
        if (afterEntries)
        {
            host.EnqueueAppendResult(DescriptorWriteResult.Open); // Root header.
            host.EnqueueDirectoryEntries([new DirectoryEntry("a", FilePathKind.Directory), new DirectoryEntry("b", FilePathKind.Directory)]);
            host.EnqueuePathInfo(directory);
            host.EnqueuePathInfo(directory);
        }
        host.EnqueueAppendResult(!appendFailed
            ? DescriptorWriteResult.Closed : DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        if (appendFailed)
            host.EnqueueAppendResult(DescriptorWriteResult.Open); // Diagnostic.
        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", "-Rl", "/root", "/zzz")));

        Assert.Equal(appendFailed ? 1 : 0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(afterEntries ? new[] { 2, 2 } : [2], host.PathInfoBatches.Select(batch => batch.Count));
        Assert.Equal(new[] { "/root", "/zzz" }, host.PathInfoBatches[0].Select(path => path.Path));
        Assert.Equal(afterEntries ? new[] { new FilePathLookup(new ShellPath("/root"), FileLinkFollowing.NoFollow) } : [], host.DirectoryListingRequests);
    }
}
