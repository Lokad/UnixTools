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
    [InlineData("")]
    [InlineData("-q")]
    [InlineData("-qq")]
    public async Task QuietnessDoesNotAuthorizeOverwrite(string options)
    {
        var host = TwoMembers();
        host.AddFile("/out/a", "old");
        host.SetStandardInput("y\n");
        var tool = Assert.IsType<Unzip>(Unzip.TryParse(BuildInvocation("unzip",
            [..options.Split(' ', StringSplitOptions.RemoveEmptyEntries), "t.zip", "-d", "out"])));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("old", host.ReadFile("/out/a"));
        Assert.Equal("B", host.ReadFile("/out/b"));
        Assert.Equal("unzip: /out/a already exists, skipping (use -o to overwrite)\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task DefaultExtractionPreservesLateArrivalsAndReportsMissingPatterns()
    {
        var host = TwoMembers();
        host.BeforeWritableOpen = path =>
        {
            if (path.Path == "/a")
                host.AddFile("/a", "new arrival");
        };
        var tool = Assert.IsType<Unzip>(Unzip.TryParse(BuildInvocation("unzip", "t.zip", "*", "missing")));
        Assert.Equal(11, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("new arrival", host.ReadFile("/a"));
        Assert.Equal("B", host.ReadFile("/b"));
        Assert.Contains("already exists", host.GetOutput(FileDescriptor.StdErr));
        Assert.Contains("filename not matched: missing", host.GetOutput(FileDescriptor.StdErr));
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
    [InlineData("-jo", "Z", 0)]
    [InlineData("-jjn", "A", 0)]
    [InlineData("-j", "A", 1)]
    [InlineData("-qj", "A", 1)]
    public async Task JunkPaths_FlattensFilesInArchiveOrderWithTheSelectedOverwritePolicy(
        string flags, string expected, int status)
    {
        var host = NestedMembers();
        var tool = Assert.IsType<Unzip>(Unzip.TryParse(BuildInvocation("unzip", flags, "t.zip", "-d", "out")));
        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(status == 1, host.GetOutput(FileDescriptor.StdErr).Contains("/out/a.txt already exists", StringComparison.Ordinal));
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
        if (flags.Contains('l'))
            Assert.Contains("   " + expected, host.GetOutput(FileDescriptor.StdOut));
        else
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

    [Theory]
    [InlineData("-p t.zip -x d/z/*", "AB", 0)]
    [InlineData("-Cp t.zip D/* -x D/A.* D/Z/*", "B", 0)]
    [InlineData("-p t.zip *.txt -x *.txt", "", 11)]
    [InlineData("-p t.zip -x *", "", 11)]
    [InlineData("-p t.zip -x", "ABZ", 0)]
    [InlineData("-Z1 t.zip -x d/z/* */", "d/a.txt\nd/b.txt\n", 0)]
    [InlineData("-tq t.zip -x d/z/* */", "No errors detected in t.zip for the 2 files tested.\n", 0)]
    [InlineData("-tq t.zip -x *", "Caution:  zero files tested in t.zip.\n", 11)]
    public async Task Exclusions_AreAppliedAfterIncludesAcrossReadModes(string args, string output, int status)
    {
        var host = NestedMembers();
        var tool = Assert.IsAssignableFrom<IShellTool>(Unzip.TryParse(BuildInvocation("unzip", args.Split(' '))));
        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.False(host.FileExists("/d/a.txt"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Exclusions_WarnForUnmatchedSuffixesIncludingRepeatedSwitches()
    {
        var host = NestedMembers();
        var tool = Assert.IsType<Unzip>(Unzip.TryParse(BuildInvocation("unzip", "-p", "t.zip", "-x", "d/z/*", "-x", "missing")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("AB", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("caution: excluded filename not matched:  -x\ncaution: excluded filename not matched:  missing\n",
            host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-jo t.zip -x d/z/* -d out", "out")]
    [InlineData("-jd -x t.zip -x d/z/*", "-x")]
    [InlineData("-jdout t.zip -x d/z/*", "out")]
    public async Task Exclusions_PreserveDestinationArgumentsAndPrecedeFlattening(string args, string directory)
    {
        var host = NestedMembers();
        var tool = Assert.IsType<Unzip>(Unzip.TryParse(BuildInvocation("unzip", args.Split(' '))));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("A", host.ReadFile($"/{directory}/a.txt"));
        Assert.Equal("B", host.ReadFile($"/{directory}/b.txt"));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Exclusions_RespectLiteralOptionBoundary()
    {
        var host = NestedMembers();
        var tool = Assert.IsType<Unzip>(Unzip.TryParse(BuildInvocation("unzip", "-p", "t.zip", "--", "-x", "d/z/*")));
        Assert.Equal(11, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("Z", host.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("filename not matched: -x", host.GetOutput(FileDescriptor.StdErr));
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
