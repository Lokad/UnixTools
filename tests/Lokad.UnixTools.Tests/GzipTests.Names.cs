using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Tree;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed partial class GzipTests
{
    [Theory]
    [InlineData("a", "a.gz", "a")]
    [InlineData("a", "a.z", "a")]
    [InlineData("a", "a.Z", "a")]
    [InlineData("a", "a-z", "a")]
    [InlineData("a.tgz", "a.tgz", "a.tar")]
    [InlineData("a.TAZ", "a.TAZ", "a.tar")]
    [InlineData("a-GZ", "a-GZ", "a")]
    [InlineData("a_z", "a_z", "a")]
    [InlineData("a.GZ", "a.GZ", "a")]
    public async Task DecompressionSeparatesLookupSuffixesFromExplicitNames(string operand, string file, string result)
    {
        var host = new MockFileSystem();
        host.AddFile("/" + file, CompressBytes("hi\n"u8.ToArray()));
        Assert.Equal(0, await RunAsync(host, "gunzip", operand));
        Assert.Equal("hi\n", host.ReadFile("/" + result));
        Assert.False(host.FileExists("/" + file));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-dc", "hi\n")]
    [InlineData("-dt", "")]
    public async Task FallbackRetainsTraversalAndStreamModes(string flags, string expected)
    {
        var host = new MockFileSystem();
        host.AddDirectory("/dir");
        var data = CompressBytes("hi\n"u8.ToArray());
        host.AddFile("/a.gz", data);
        Assert.Equal(0, await RunAsync(host, "gzip", flags, "dir/../a"));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(data, host.ReadFileBytes("/a.gz"));
        Assert.False(host.FileExists("/a"));
        Assert.Equal("/dir/../a.gz", Assert.Single(host.ResolutionBatches[1]).Path);
    }

    [Theory]
    [InlineData("-S.x", "--suffix=.y", ".y")]
    [InlineData("--suffix=.y", "-S.x", ".x")]
    [InlineData("-S", ".ä", ".ä")]
    [InlineData("-S.x", "-S=", "=")]
    public async Task FinalSuffixDeterminesBothOutputAndLookup(string first, string last, string suffix)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "custom\n");
        Assert.Equal(0, await RunAsync(host, "gzip", first, last, "a"));
        AssertMember(host.ReadFileBytes("/a" + suffix), "custom\n"u8);
        Assert.False(host.FileExists("/a"));
        host.AddFile("/a.gz", CompressBytes("other"u8.ToArray()));
        Assert.Equal(0, await RunAsync(host, "gunzip", first, last, "a"));
        Assert.Equal("custom\n", host.ReadFile("/a"));
        Assert.True(host.FileExists("/a.gz"));
        Assert.False(host.FileExists("/a" + suffix));
    }

    [Theory]
    [InlineData("a.gz")]
    [InlineData("a.tgz")]
    [InlineData("a/")]
    [InlineData("a/.")]
    [InlineData("absent/../a")]
    public async Task UnsafeTraversalOrKnownSuffixCannotSelectAnotherInput(string name)
    {
        var host = new MockFileSystem();
        if (name != "a.gz")
            host.AddFile("/a.gz", CompressBytes("other"u8.ToArray()));
        host.AddFile("/a.tgz.gz", CompressBytes("other"u8.ToArray()));
        host.AddFile("/a.gz.gz", CompressBytes("other"u8.ToArray()));
        Assert.Equal(1, await RunAsync(host, "gunzip", "-c", name));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("denied")]
    [InlineData("open")]
    [InlineData("corrupt")]
    public async Task FallbackNeverMasksAnExistingLiteralFailure(string failure)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "bad");
        host.AddFile("/a.gz", CompressBytes("other"u8.ToArray()));
        if (failure == "denied")
            host.BeforeGetPathInfo = _ => throw new PermissionDeniedException("denied");
        if (failure == "open")
            host.AddReadOpenError("/a", "input unavailable\n");
        Assert.Equal(1, await RunAsync(host, "gunzip", "-c", "a"));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Single(host.ResolutionBatches);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task FallbackRetainsNoFollowForNamedOutput()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Missing));
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.SymbolicLink));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        Assert.Equal(1, await RunAsync(host, "gunzip", "a"));
        Assert.Equal("/a.gz", host.PathInfoRequests[1].Path);
        Assert.All(host.PathInfoRequests, lookup => Assert.Equal(FileLinkFollowing.NoFollow, lookup.LinkFollowing));
        Assert.Empty(host.WritableOpenRequests);
        Assert.Empty(host.DeleteFileRequests);
    }

    [Theory]
    [InlineData("-S", "")]
    [InlineData("--suffix", "/../b")]
    [InlineData("-S", "1234567890123456789012345678901")]
    public void InvalidSuffixFailsBeforeOpeningAnyInput(string flag, string value)
    {
        Assert.IsType<Error>(Gzip.TryParse(BuildInvocation("gzip", flag, value, "a")));
    }
}
