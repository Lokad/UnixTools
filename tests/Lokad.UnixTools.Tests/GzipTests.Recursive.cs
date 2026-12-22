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

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task ForcedWalkDoesNotDeleteOutputWhenItAlsoAppearedInTheListing(bool compress, bool reverse)
    {
        var host = new MockFileSystem();
        var paths = compress ? new[] { "/d/a", "/d/a.gz" } : ["/d/a.gz", "/d/a.gz.gz"];
        foreach (var i in reverse ? new[] { 1, 0 } : [0, 1])
        {
            var bytes = (i == 0 ? "first"u8 : "second"u8).ToArray();
            host.AddFile(paths[i], compress ? bytes : CompressBytes(bytes));
        }

        Assert.Equal(0, await RunAsync(host, compress ? "gzip" : "gunzip", "-fr", "d"));
        if (compress)
        {
            Assert.False(host.FileExists("/d/a"));
            AssertMember(host.ReadFileBytes("/d/a.gz"), "first"u8);
            AssertMember(host.ReadFileBytes("/d/a.gz.gz"), "second"u8);
        }
        else
        {
            Assert.Equal("first", host.ReadFile("/d/a"));
            Assert.Equal("second", host.ReadFile("/d/a.gz"));
            Assert.False(host.FileExists("/d/a.gz.gz"));
        }
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task FailedInputCannotBeReplacedByALaterSibling()
    {
        var host = new MockFileSystem();
        var valid = CompressBytes("next"u8.ToArray());
        host.AddFile("/d/a.gz.gz", valid);
        host.AddFile("/d/a.gz", "corrupt");
        Assert.Equal(1, await RunAsync(host, "gunzip", "-fr", "d"));
        Assert.Equal("corrupt", host.ReadFile("/d/a.gz"));
        Assert.Equal(valid, host.ReadFileBytes("/d/a.gz.gz"));
        Assert.False(host.FileExists("/d/a"));
        Assert.Contains("Conflicting recursive output", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task TwoRecognizedSuffixesCannotPublishTheSameOutput()
    {
        var host = new MockFileSystem();
        var other = CompressBytes("other"u8.ToArray());
        host.AddFile("/d/a.z", other);
        host.AddFile("/d/a.gz", CompressBytes("first"u8.ToArray()));
        Assert.Equal(1, await RunAsync(host, "gunzip", "-rf", "d"));
        Assert.Equal("first", host.ReadFile("/d/a"));
        Assert.Equal(other, host.ReadFileBytes("/d/a.z"));
        Assert.False(host.FileExists("/d/a.gz"));
        Assert.Contains("Conflicting recursive output", host.GetOutput(FileDescriptor.StdErr));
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
