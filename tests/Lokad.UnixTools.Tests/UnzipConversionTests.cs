using System.IO.Compression;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class UnzipConversionTests
{
    [Theory]
    [InlineData("-q", 0, "Dir/ÉMiX")]
    [InlineData("-qL", 3, "Dir/ÉMiX")]
    [InlineData("-qL", 0, "dir/Émix")]
    [InlineData("-qLL", 3, "dir/Émix")]
    [InlineData("-qL -L", 3, "dir/Émix")]
    [InlineData("-qLLL", 3, "dir/Émix")]
    public async Task CaseConversionUsesOriginThenAppliesToAllAsciiLetters(string flags, byte system, string name)
    {
        var host = Archive("Dir/ÉMiX", "abc"u8, system, false);
        Assert.Equal(0, await RunAsync(host, flags, name));
        Assert.Equal("abc", host.ReadFile("/" + name));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-qLaL", "mix", "a\r\n")]
    [InlineData("-qaLa", "MiX", "a\n")]
    [InlineData("-qLa -aL", "mix", "a\n")]
    public async Task InterleavedFlagsAdvanceOnlyTheirOwnConversionLevel(string flags, string name, string expected)
    {
        var host = Archive("MiX", "a\r\n"u8, 3, false);
        Assert.Equal(0, await RunAsync(host, flags, "*"));
        Assert.Equal(expected, host.ReadFile("/" + name));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-qlL", "MiX")]
    [InlineData("-qqlLL", "^mix")]
    [InlineData("-qqvLL", "^mix")]
    public async Task ListingMarksConvertedNames(string flags, string expected)
    {
        var host = Archive("MiX", "abc"u8, 3, false);
        Assert.Equal(0, await RunAsync(host, flags, "*"));
        Assert.Contains(" " + expected + "\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.False(host.FileExists("/mix"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-qLL", 1, "first")]
    [InlineData("-nLL", 0, "first")]
    [InlineData("-LLjo", 0, "last")]
    public async Task LowercasingKeepsTheUsualCollisionPolicy(string flags, int status, string expected)
    {
        var host = new MockFileSystem();
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var first = zip.CreateEntry("ABC").Open())
                first.Write("first"u8);
            using var last = zip.CreateEntry("abc").Open();
            last.Write("last"u8);
        }
        host.AddFile("/t.zip", buffer.ToArray());
        Assert.Equal(status, await RunAsync(host, flags, "*"));
        Assert.Equal(expected, host.ReadFile("/abc"));
        Assert.False(host.FileExists("/ABC"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task LowercasingAndJunkPathsCannotHideUnsafeOriginalNames()
    {
        var host = Archive("../OUT", "data"u8, 3, false);
        Assert.Equal(1, await RunAsync(host, "-qLLjo", "*"));
        Assert.Contains("unsafe member", host.GetOutput(FileDescriptor.StdErr));
        Assert.False(host.FileExists("/out"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-p", true, false)]
    [InlineData("-pa", false, false)]
    [InlineData("-pa", true, true)]
    [InlineData("-paa", false, true)]
    [InlineData("-a -pa", false, true)]
    [InlineData("-qaaa", false, true)]
    [InlineData("-qDD", true, false)]
    [InlineData("-D -b", true, false)]
    [InlineData("-aa -b", true, false)]
    [InlineData("-b -aa", false, true)]
    [InlineData("-aa -ba", false, false)]
    [InlineData("-aa -bb -aa", false, true)]
    public async Task TextConversionFollowsCrcAndSurvivesSplitCrLf(string flags, bool text, bool converted)
    {
        var bytes = new byte[65535].Concat("\r\nA\rB\r\r\n\u001a\0C\r"u8.ToArray()).ToArray();
        bytes[0] = 0xff;
        var host = Archive("a", bytes, 3, text);
        Assert.Equal(0, await RunAsync(host, flags, "*"));
        var actual = flags.Contains('p') ? host.GetOutputBytes(FileDescriptor.StdOut) : host.ReadFileBytes("/a");
        Assert.Equal(converted ? bytes[..65535].Concat("\nA\nB\n\n\0C\n"u8.ToArray()).ToArray() : bytes, actual);
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task ForcedConversionStillReportsCorruptPayload()
    {
        var host = new MockFileSystem();
        host.AddFile("/t.zip", ZipTestHelpers.BadCrcArchive());
        Assert.Equal(2, await RunAsync(host, "-paa", "*"));
        Assert.Contains("CRC", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    private static MockFileSystem Archive(string name, ReadOnlySpan<byte> data, byte system, bool text)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var member = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
            member.Write(data);
        }
        var bytes = buffer.ToArray();
        // Pin both central-directory fields independently of the OS running the test.
        var header = bytes.AsSpan().LastIndexOf("PK\x01\x02"u8);
        Assert.True(header >= 0);
        bytes[header + 5] = system;
        bytes[header + 36] = text ? (byte)1 : (byte)0;
        var host = new MockFileSystem();
        host.AddFile("/t.zip", bytes);
        return host;
    }

    private static Task<int> RunAsync(MockFileSystem host, string flags, string pattern) =>
        Assert.IsType<Unzip>(Unzip.TryParse(BuildInvocation("unzip", [..flags.Split(' '), "t.zip", pattern])))
            .ExecuteAsync(host, CancellationToken.None);
}
