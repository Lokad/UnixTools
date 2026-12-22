using System.Buffers.Binary;
using System.Text;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed partial class GzipTests
{
    [Theory]
    [InlineData("-nN", true)]
    [InlineData("-N -n", false)]
    [InlineData("-NnN", true)]
    [InlineData("-nNn", false)]
    [InlineData("--name --name", true)]
    [InlineData("--name --no-name", false)]
    [InlineData("-n --name", true)]
    [InlineData("-S -N", false)]
    [InlineData("-k", false)]
    public async Task OriginalNameAndTimeFollowFinalSwitch(string flags, bool name)
    {
        foreach (var content in new[] { "", "text" })
        {
            var host = new MockFileSystem();
            host.AddFile("/dir/é", content, DateTimeOffset.FromUnixTimeSeconds(1700000000));
            Assert.Equal(0, await RunAsync(host, "gzip", ["-c", ..flags.Split(' '), "dir/é"]));
            var encoded = host.GetOutputBytes(FileDescriptor.StdOut);
            Assert.Equal(name ? 8 : 0, encoded[3]);
            Assert.Equal(name ? 1700000000u : 0u, BinaryPrimitives.ReadUInt32LittleEndian(encoded.AsSpan(4)));
            if (name)
                Assert.Equal("é\0"u8, encoded.AsSpan(10, 3));
            AssertMember(encoded, Encoding.UTF8.GetBytes(content));
            Assert.Equal(0, host.OpenFileCount);
        }
    }

    [Theory]
    [InlineData(-1, 2)]
    [InlineData(0, 2)]
    [InlineData(4294967295, 0)]
    [InlineData(4294967296, 2)]
    public async Task UnrepresentableTimeWarnsAndStoresZero(long time, int status)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "data", DateTimeOffset.FromUnixTimeSeconds(time));
        Assert.Equal(status, await RunAsync(host, "gzip", "-Nc", "a"));
        var encoded = host.GetOutputBytes(FileDescriptor.StdOut);
        Assert.Equal(status == 2 ? 0u : uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(encoded.AsSpan(4)));
        Assert.Equal(status == 2, host.GetOutput(FileDescriptor.StdErr).Length > 0);
        AssertMember(encoded, "data"u8);
    }

    [Theory]
    [InlineData("-N", "real")]
    [InlineData("-Nn", "t")]
    [InlineData("-NnN", "real")]
    [InlineData("-nNn", "t")]
    [InlineData("--no-name --name", "real")]
    public async Task RestoreFirstHeaderNameThroughSplitReadsAndExtraFields(string flags, string expected)
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = 1 };
        byte[] source = [..NamedMember("real"u8), ..NamedMember("other"u8)];
        host.AddFile("/dir/t.gz", source);
        Assert.Equal(0, await RunAsync(host, "gunzip", ["-k", ..flags.Split(' '), "dir/t.gz"]));
        Assert.Equal("hi\nhi\n", host.ReadFile("/dir/" + expected));
        Assert.False(host.FileExists(expected == "real" ? "/dir/t" : "/dir/real"));
        Assert.False(host.FileExists("/dir/other"));
        Assert.Equal(source, host.ReadFileBytes("/dir/t.gz"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task HeaderListingUsesStoredTimeAndRelativeNameWithoutRestoringEither()
    {
        var host = new MockFileSystem { BeforeWritableOpen = _ => Assert.Fail("Unexpected file creation") };
        host.AddFile("/dir/t.gz", NamedMember("real"u8), DateTimeOffset.UnixEpoch);
        Assert.Equal(0, await RunAsync(host, "gzip", "-lvN", "dir/t.gz"));
        var listing = host.GetOutput(FileDescriptor.StdOut);
        Assert.Contains("Jan  1 00:28", listing);
        Assert.EndsWith("dir/real\n", listing);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("/root")]
    [InlineData("../out")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("a\nb")]
    [InlineData("t.gz")]
    [InlineData(null)]
    public async Task UnsafeOriginalNamesFailBeforeWriting(string? name)
    {
        var host = new MockFileSystem { BeforeWritableOpen = _ => Assert.Fail("Unexpected file creation") };
        var source = NamedMember(name == null ? [0xff] : Encoding.UTF8.GetBytes(name));
        host.AddFile("/d/t.gz", source);
        Assert.Equal(1, await RunAsync(host, "gunzip", "-Nf", "d/t.gz"));
        Assert.NotEmpty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(source, host.ReadFileBytes("/d/t.gz"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-N")]
    [InlineData("-Nf")]
    public async Task HeaderCannotRedirectOverwritePermission(string flags)
    {
        var host = new MockFileSystem();
        host.AddFile("/t.gz", NamedMember("real"u8));
        host.BeforeWritableOpen = path => host.AddFile(path.Path, "arrival");
        Assert.Equal(2, await RunAsync(host, "gunzip", flags, "t.gz"));
        Assert.Equal("arrival", host.ReadFile("/real"));
        Assert.True(host.FileExists("/t.gz"));
        Assert.False(host.FileExists("/t"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task CorruptNamedMemberRemovesOnlyItsOwnIncompleteOutput()
    {
        var host = new MockFileSystem();
        var source = NamedMember("real"u8);
        source[^8] ^= 1;
        host.AddFile("/t.gz", source);
        host.AddFile("/t", "kept");
        Assert.Equal(1, await RunAsync(host, "gunzip", "-N", "t.gz"));
        Assert.Equal("kept", host.ReadFile("/t"));
        Assert.Equal(source, host.ReadFileBytes("/t.gz"));
        Assert.False(host.FileExists("/real"));
        Assert.Equal(0, host.OpenFileCount);
    }

    // FEXTRA, FNAME and FCOMMENT before the known member's raw compressed body.
    private static byte[] NamedMember(ReadOnlySpan<byte> name) =>
        [0x1f, 0x8b, 8, 28, 0xa4, 6, 0, 0, 2, 255, 4, 0, 42, 43, 0, 0, ..name, 0, 65, 0, ..HiMember()[10..]];
}
