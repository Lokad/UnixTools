using System.Buffers.Binary;
using System.IO.Compression;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class ZipOptionTests
{
    [Theory]
    [InlineData("-0", 0)]
    [InlineData("-9", 8)]
    [InlineData("-09", 0)]
    [InlineData("-9 -0", 0)]
    [InlineData("-qqjjrr6", 8)]
    [InlineData("--quiet -q -1 -9", 8)]
    [InlineData("--compression-level 0 -9", 0)]
    [InlineData("--compression-level=7 --compression-level 0", 0)]
    public async Task RepeatedFlagsWriteOneMemberWithSelectedMethod(string options, int method)
    {
        var host = new MockFileSystem();
        host.AddFile("/dir/data", new string('z', 4096));
        var zip = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation(
            "zip", [..options.Split(' '), "t.zip", "dir/data"])));
        Assert.Equal(0, await zip.ExecuteAsync(host, CancellationToken.None));

        var archive = host.ReadFileBytes("/t.zip");
        Assert.Equal(method, BinaryPrimitives.ReadUInt16LittleEndian(archive.AsSpan(8)));
        using var directory = new ZipArchive(new MemoryStream(archive));
        var member = Assert.Single(directory.Entries);
        Assert.Equal(options.Contains('j') ? "data" : "dir/data", member.FullName);
        Assert.Equal(4096, member.Length);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public void InvalidLevelCannotBeMaskedByLaterSelection() =>
        Assert.IsType<Error>(Zip.TryParse(ZipTestHelpers.Invocation(
            "zip", "--compression-level", "10", "--compression-level=3", "t.zip", "a")));

    [Theory]
    [InlineData("-tq", "", "No errors detected in compressed data of t.zip.\n")]
    [InlineData("-tq", "a", "No errors detected in t.zip for the 1 file tested.\n")]
    [InlineData("-tq", "*", "No errors detected in t.zip for the 2 files tested.\n")]
    [InlineData("-tqq", "", "")]
    [InlineData("-q -tq", "a", "")]
    public async Task TestSummaryRespectsQuietLevel(string flags, string pattern, string stdout)
    {
        var host = TwoMembers();
        var tool = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation(
            "unzip", [..flags.Split(' '), "t.zip", ..pattern.Split(' ', StringSplitOptions.RemoveEmptyEntries)])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(stdout, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.False(host.FileExists("/a"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-nnq", false)]
    [InlineData("-on", true)]
    [InlineData("-no", true)]
    public async Task NeverOverwriteProtectsLateArrivalsAndContinues(string flags, bool warning)
    {
        var host = TwoMembers();
        host.BeforeWritableOpen = path =>
        {
            if (path.Path == "/a")
                host.AddFile("/a", "old");
        };
        var unzip = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", flags, "t.zip")));
        Assert.Equal(0, await unzip.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("old", host.ReadFile("/a"));
        Assert.Equal("B", host.ReadFile("/b"));
        Assert.Equal(warning, host.GetOutput(FileDescriptor.StdErr).Contains("ignoring -o", StringComparison.Ordinal));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task NeverOverwriteStillReportsWriteFailure()
    {
        var host = TwoMembers();
        host.FailOpenFileAppends = true;
        var unzip = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", "-n", "t.zip")));
        Assert.Equal(1, await unzip.ExecuteAsync(host, CancellationToken.None));
        Assert.NotEmpty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task NeverOverwriteReportsAnAlreadyExistsErrorDuringPublication()
    {
        var host = TwoMembers();
        host.AfterDescriptorClose = _ => new OperationError("publication failed\n") { Kind = OperationErrorKind.AlreadyExists };
        var unzip = Assert.IsType<Unzip>(Unzip.TryParse(BuildInvocation("unzip", "-n", "t.zip")));
        Assert.Equal(1, await unzip.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("publication failed", host.GetOutput(FileDescriptor.StdErr));
        Assert.False(host.FileExists("/b"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-jo", "Z")]
    [InlineData("-jjn", "A")]
    [InlineData("-j", "Z")]
    public async Task JunkPaths_FlattensFilesInArchiveOrderWithTheSelectedOverwritePolicy(string flags, string expected)
    {
        var host = NestedMembers();
        var tool = Assert.IsType<Unzip>(Unzip.TryParse(BuildInvocation("unzip", flags, "t.zip", "-d", "out")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.ReadFile("/out/a.txt"));
        Assert.Equal("B", host.ReadFile("/out/b.txt"));
        Assert.False(host.FileExists("/out/d/a.txt"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-jjCCp", "Z")]
    [InlineData("-jCl", "d/z/a.txt\n")]
    public async Task JunkPaths_MatchesOriginalMemberNames(string flags, string expected)
    {
        var host = NestedMembers();
        var tool = Assert.IsType<Unzip>(Unzip.TryParse(BuildInvocation("unzip", flags, "t.zip", "D/Z/*.TXT")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.False(host.FileExists("/a.txt"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task JunkPaths_DoesNotConcealUnsafeMemberNames()
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            zip.CreateEntry("../a.txt");
        var host = new MockFileSystem();
        host.AddFile("/t.zip", buffer.ToArray());
        var tool = Assert.IsType<Unzip>(Unzip.TryParse(BuildInvocation("unzip", "-j", "t.zip")));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("unsafe member", host.GetOutput(FileDescriptor.StdErr));
        Assert.False(host.FileExists("/a.txt"));
        Assert.Equal(0, host.OpenFileCount);
    }

    private static MockFileSystem NestedMembers()
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            zip.CreateEntry("d/");
            using (var a = zip.CreateEntry("d/a.txt").Open()) a.Write("A"u8);
            using (var b = zip.CreateEntry("d/b.txt").Open()) b.Write("B"u8);
            using (var z = zip.CreateEntry("d/z/a.txt").Open()) z.Write("Z"u8);
        }
        var host = new MockFileSystem();
        host.AddFile("/t.zip", buffer.ToArray());
        return host;
    }

    private static MockFileSystem TwoMembers()
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var a = zip.CreateEntry("a").Open()) a.Write("A"u8);
            using (var b = zip.CreateEntry("b").Open()) b.Write("B"u8);
        }
        var host = new MockFileSystem();
        host.AddFile("/t.zip", buffer.ToArray());
        return host;
    }
}
