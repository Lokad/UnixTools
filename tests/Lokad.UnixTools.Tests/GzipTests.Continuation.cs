using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed partial class GzipTests
{
    [Theory]
    [InlineData("-l", "crc", 1, true)]
    [InlineData("-l", "truncated", 1, false)]
    [InlineData("-fl", "single", 2, true)]
    [InlineData("-fl", "empty", 1, true)]
    public async Task ListingContinuationDistinguishesShortInputAndMemberRejection(
        string mode, string kind, int status, bool listsNext)
    {
        var host = new MockFileSystem();
        var member = CompressBytes("A"u8.ToArray());
        byte[] first = kind switch
        {
            "single" => [..member, 33],
            "empty" => [],
            "truncated" => member[..^1],
            _ => member
        };
        if (kind == "crc")
            first[^8] ^= 1;
        host.AddFile("/a.gz", first);
        host.AddFile("/next.gz", CompressBytes("B"u8.ToArray()));

        Assert.Equal(status, await RunAsync(host, "gunzip", mode, "a.gz", "next.gz"));
        Assert.Equal(listsNext, host.GetOutput(FileDescriptor.StdOut).Contains("next"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-c")]
    [InlineData("-d")]
    [InlineData("-k")]
    [InlineData("-r")]
    public async Task FatalMemberStopsBeforeNextInput(string mode)
    {
        var host = new MockFileSystem();
        byte[] first = [..CompressBytes("A\n"u8.ToArray()), 33];
        var second = CompressBytes("B\n"u8.ToArray());
        host.AddFile("/d/a.gz", first);
        host.AddFile("/d/b.gz", second);
        string[] paths = mode == "-r" ? ["d"] : ["d/a.gz", "d/b.gz"];

        Assert.Equal(1, await RunAsync(host, "gunzip", [mode, ..paths]));
        Assert.Single(host.ResolutionBatches);
        Assert.Contains("unexpected end", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(mode == "-c" ? "A\n" : "", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(first, host.ReadFileBytes("/d/a.gz"));
        Assert.Equal(second, host.ReadFileBytes("/d/b.gz"));
        Assert.False(host.FileExists("/d/a"));
        Assert.False(host.FileExists("/d/b"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("plain", 1, "B")]
    [InlineData("tail", 2, "AB")]
    [InlineData("crc", 1, "A")]
    [InlineData("short", 1, "A")]
    public async Task ContinuationDependsOnTheFailure(string kind, int status, string expected)
    {
        var host = new MockFileSystem();
        var member = CompressBytes("A"u8.ToArray());
        byte[] first = kind switch
        {
            "plain" => "plain"u8.ToArray(),
            "tail" => [..member, 33, 33],
            "short" => member[..^1],
            _ => member
        };
        if (kind == "crc")
            first[^8] ^= 1;
        host.SetStandardInputBytes(first);
        host.AddFile("/b.gz", CompressBytes("B"u8.ToArray()));

        Assert.Equal(status, await RunAsync(host, "gunzip", "-c", "-", "b.gz"));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.NotEmpty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-fc", "00", 65536)]
    [InlineData("-cf", "21", 1)]
    [InlineData("-f -c", "000061", 2)]
    [InlineData("-c -f", "616263", 65536)]
    [InlineData("-ft", "21", 1)]
    public async Task ForcedDecodingIncludesPlainBytesAfterMembers(string mode, string hex, int window)
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = window };
        var suffix = Convert.FromHexString(hex);
        host.SetStandardInputBytes([..CompressBytes("a"u8.ToArray()), ..CompressBytes("b"u8.ToArray()), ..suffix]);
        Assert.Equal(0, await RunAsync(host, "gunzip", mode.Split(' ')));
        byte[] expected = mode == "-ft" ? [] : [.. "ab"u8, ..suffix];
        Assert.Equal(expected, host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("", 1)]
    [InlineData("706C61696E", 1)]
    [InlineData("1F8B0800", 1)]
    [InlineData("1F8B080800000000000061", 1)]
    [InlineData("1F8B081000000000000061", 1)]
    [InlineData("1F8B08020000000000006162", 1)]
    [InlineData("1F8B0800000000000000", 2)]
    public async Task OnlyTheHeaderIsValidatedBeforeTheDestination(string hex, int status)
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = 1 };
        var bytes = Convert.FromHexString(hex);
        host.AddFile("/a.gz", bytes);
        host.AddFile("/a", "kept");

        Assert.Equal(status, await RunAsync(host, "gunzip", "-k", "a.gz"));
        Assert.Equal(status == 2, host.GetOutput(FileDescriptor.StdErr).Contains("already exists"));
        Assert.Equal("kept", host.ReadFile("/a"));
        Assert.Equal(bytes, host.ReadFileBytes("/a.gz"));
        Assert.Equal(0, host.OpenFileCount);
    }
}
