using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed partial class GzipTests
{
    [Theory]
    [InlineData("-kr", true)]
    [InlineData("-kr -r", true)]
    [InlineData("--recursive --keep", true)]
    [InlineData("-rr", false)]
    public async Task RecursiveCompressionUsesEachListedVersionOnce(string flags, bool keep)
    {
        var host = new MockFileSystem();
        host.AddFile("/d/sub/a", "a");
        host.AddFile("/d/.hidden", "b");
        host.AddFile("/d/other.gz", "unchanged");
        Assert.Equal(0, await RunAsync(host, "gzip", [..flags.Split(' '), "d"]));
        AssertMember(host.ReadFileBytes("/d/sub/a.gz"), "a"u8);
        AssertMember(host.ReadFileBytes("/d/.hidden.gz"), "b"u8);
        Assert.Equal("unchanged", host.ReadFile("/d/other.gz"));
        Assert.Equal(keep, host.FileExists("/d/sub/a"));
        Assert.Equal(keep, host.FileExists("/d/.hidden"));
        Assert.Single(host.ResolutionBatches);
        Assert.Equal(2, host.DirectoryListingBatches.Count);
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-kr", true)]
    [InlineData("-krr", true)]
    [InlineData("-r", false)]
    public async Task RecursiveDecompressionSelectsRecognizedSuffixes(string flags, bool keep)
    {
        var host = new MockFileSystem();
        host.AddFile("/d/sub/a.tgz", CompressBytes("abc"u8.ToArray()));
        host.AddFile("/d/sub/other", "plain");
        Assert.Equal(0, await RunAsync(host, "gunzip", flags, "d"));
        Assert.Equal("abc", host.ReadFile("/d/sub/a.tar"));
        Assert.Equal(keep, host.FileExists("/d/sub/a.tgz"));
        Assert.Equal("plain", host.ReadFile("/d/sub/other"));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task PartialListingCannotAuthorizeChangesInThatDirectory()
    {
        var host = new MockFileSystem
        {
            IncompleteListing = path => path.Path == "/d/sub" ? new OperationError("partial\n") : null
        };
        host.AddFile("/d/sub/data", "abc");
        host.AddFile("/d/other", "def");
        Assert.Equal(1, await RunAsync(host, "gzip", "-r", "d"));
        Assert.Equal("abc", host.ReadFile("/d/sub/data"));
        Assert.False(host.FileExists("/d/sub/data.gz"));
        AssertMember(host.ReadFileBytes("/d/other.gz"), "def"u8);
        Assert.Equal("gzip: d/sub: partial\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-rf")]
    [InlineData("-rc")]
    [InlineData("-rt")]
    public async Task DiscoveredLinksAndFifosAreNeverFollowedOrOpened(string flags)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        host.EnqueueDirectoryEntries([new DirectoryEntry("loop", FilePathKind.SymbolicLink),
            new DirectoryEntry("pipe", FilePathKind.Fifo)]);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        Assert.Equal(1, await RunAsync(host, "gzip", flags, "d"));
        Assert.Single(host.DirectoryListingRequests);
        Assert.Equal(FileLinkFollowing.NoFollow, Assert.Single(Assert.Single(host.ResolutionBatches)).LinkFollowing);
        Assert.Empty(host.WritableOpenRequests);
        Assert.Empty(host.DeleteFileRequests);
        Assert.Empty(host.ClosedDescriptors);
        Assert.Equal(2, host.Appends.Count);
        Assert.All(host.Appends, item => Assert.Equal(FileDescriptor.StdErr, item.Descriptor));
    }

    [Fact]
    public async Task RecursiveStreamDecodingBorrowsOutputAndLeavesInputsAlone()
    {
        var host = new MockFileSystem();
        host.AddFile("/d/sub/a.gz", CompressBytes("abc"u8.ToArray()));
        Assert.Equal(0, await RunAsync(host, "gunzip", "-rc", "d"));
        Assert.Equal("abc", host.GetOutput(FileDescriptor.StdOut));
        Assert.True(host.FileExists("/d/sub/a.gz"));
        Assert.False(host.FileExists("/d/sub/a"));
        Assert.Equal(0, host.OpenFileCount);
    }
}
