using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed partial class GzipTests
{
    [Theory]
    [InlineData("-k", 1, 1)]
    [InlineData("-k", 512, 65536)]
    [InlineData("-c", 1, 23)]
    [InlineData("-t", 512, 2)]
    [InlineData("-l", 1, 65536)]
    [InlineData("-Nk", 512, 65536)]
    public async Task ZeroPaddingAfterVerifiedMembersIsAccepted(string mode, int padding, int window)
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = window };
        byte[] archive = [..CompressBytes("a"u8.ToArray()), ..CompressBytes("bc\n"u8.ToArray()), ..new byte[padding]];
        host.AddFile("/x.gz", archive);

        Assert.Equal(0, await RunAsync(host, "gunzip", mode, "x.gz"));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(mode == "-c" ? "abc\n" : "", host.GetOutput(FileDescriptor.StdOut));
        if (mode.Contains('k'))
            Assert.Equal("abc\n", host.ReadFile("/x"));
        else
            Assert.False(host.FileExists("/x"));
        Assert.Equal(archive, host.ReadFileBytes("/x.gz"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("210A", 65536, 2, "trailing garbage")]
    [InlineData("210A", 1, 2, "trailing garbage")]
    [InlineData("000021", 2, 2, "trailing garbage")]
    [InlineData("1F00", 1, 2, "trailing garbage")]
    [InlineData("21", 1, 1, "unexpected end")]
    [InlineData("1F8B", 1, 1, "invalid compressed data")]
    public async Task TrailingDataDistinguishesWarningsFromFailedMembers(string hex, int window, int status, string message)
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = window };
        byte[] archive = [..CompressBytes("abc\n"u8.ToArray()), ..Convert.FromHexString(hex)];
        host.AddFile("/x.gz", archive);

        Assert.Equal(status, await RunAsync(host, "gunzip", "-k", "x.gz"));
        Assert.Contains(message, host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(archive, host.ReadFileBytes("/x.gz"));
        if (status == 2)
            Assert.Equal("abc\n", host.ReadFile("/x"));
        else
            Assert.False(host.FileExists("/x"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-cq", 2, "")]
    [InlineData("-c", 2, "\ngzip: stdin: decompression OK, trailing garbage ignored\n")]
    public async Task TrailingGarbageKeepsOutputAndStatusWhenQuiet(string flags, int status, string error)
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes([..CompressBytes("hello"u8.ToArray()), 33, 33]);
        Assert.Equal(status, await RunAsync(host, "gunzip", flags));
        Assert.Equal("hello", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(error, host.GetOutput(FileDescriptor.StdErr));
    }
}
