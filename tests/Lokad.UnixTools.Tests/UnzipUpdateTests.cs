using System.Buffers.Binary;
using System.IO.Compression;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class UnzipUpdateTests
{
    private static readonly DateTimeOffset ArchiveTime = DateTimeOffset.FromUnixTimeSeconds(1700000000);

    [Theory]
    [InlineData("-quo", true)]
    [InlineData("-qou -u", true)]
    [InlineData("-qof", false)]
    [InlineData("-qoff", false)]
    [InlineData("-qouf", false)]
    [InlineData("-qofu", false)]
    [InlineData("-qun", true)]
    public async Task FreshenRestrictsUpdateAndNeverCreatesParents(string flags, bool create)
    {
        var host = Fixture(null);
        Assert.Equal(0, await RunAsync(host, flags + " -dout"));
        Assert.Equal(create, host.FileExists("/out/d/MiX"));
        var result = await host.ResolvePathsAsync([new FilePathLookup(new ShellPath("/out"), FileLinkFollowing.Follow)],
            FilePathInfoRequest.KindOnly, FileSnapshotRequest.None, CancellationToken.None);
        Assert.Equal(create ? FilePathKind.Directory : FilePathKind.Missing, Assert.Single(result).Info.Kind);
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-qou", -2, "new")]
    [InlineData("-qof", -2, "new")]
    [InlineData("-qou", -1, "old")]
    [InlineData("-qof", 0, "old")]
    [InlineData("-qou", 0, "old")]
    [InlineData("-qou", 1, "old")]
    [InlineData("-qof", 2, "old")]
    [InlineData("-qun", -2, "old")]
    [InlineData("-qu", 2, "old")]
    public async Task DosTimeRoundsDestinationUpToTheNextEvenSecond(string flags, int delta, string expected)
    {
        var host = Fixture(null);
        host.AddFile("/d/MiX", "old", ArchiveTime.AddSeconds(delta));
        Assert.Equal(0, await RunAsync(host, flags));
        Assert.Equal(expected, host.ReadFile("/d/MiX"));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(1, "new")]
    [InlineData(0, "old")]
    [InlineData(-1, "old")]
    public async Task LocalUnixTimeHasOneSecondPrecisionAndOverridesDosTime(int delta, string expected)
    {
        var host = Fixture(delta);
        host.AddFile("/mix", "old", ArchiveTime.AddMilliseconds(500));
        Assert.Equal(0, await RunAsync(host, "-LLjfo"));
        Assert.Equal(expected, host.ReadFile("/mix"));
        Assert.False(host.FileExists("/d/MiX"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-qf")]
    [InlineData("-qu")]
    public async Task TimeSelectionDoesNotAuthorizeOverwrite(string flags)
    {
        var host = Fixture(null);
        host.AddFile("/d/MiX", "old", ArchiveTime.AddDays(-1));
        host.SetStandardInput("y\n");
        Assert.Equal(1, await RunAsync(host, flags));
        Assert.Equal("old", host.ReadFile("/d/MiX"));
        Assert.Contains("use -o", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-fn")]
    [InlineData("-nf")]
    [InlineData("-tuf")]
    [InlineData("-pu")]
    [InlineData("-fc")]
    public async Task ConflictsFailBeforeReadingArchive(string flags)
    {
        var host = new MockFileSystem();
        Assert.Equal(10, await RunAsync(host, flags));
        Assert.Empty(host.ResolutionBatches);
        Assert.NotEmpty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task UpdateCannotOverwriteAnUncomparedLateArrival()
    {
        var host = Fixture(null);
        host.BeforeWritableOpen = path => host.AddFile(path.Path, "late", ArchiveTime.AddDays(1));
        Assert.Equal(1, await RunAsync(host, "-qou"));
        Assert.Equal("late", host.ReadFile("/d/MiX"));
        Assert.Equal(0, host.OpenFileCount);
    }

    private static MockFileSystem Fixture(int? unixOffset)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            var member = zip.CreateEntry("d/MiX");
            member.LastWriteTime = ArchiveTime;
            using var stream = member.Open();
            stream.Write("new"u8);
        }
        var bytes = buffer.ToArray();
        if (unixOffset is { } delta)
        {
            // Insert a local UT field without changing the central directory timestamp.
            var start = 30 + BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(26));
            var length = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(28));
            var extra = new byte[] { 0x55, 0x54, 5, 0, 1, 0, 0, 0, 0 };
            BinaryPrimitives.WriteInt32LittleEndian(extra.AsSpan(5), (int)ArchiveTime.ToUnixTimeSeconds() + delta);
            bytes = [..bytes[..start], ..extra, ..bytes[start..]];
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(28), checked((ushort)(length + extra.Length)));
            var offset = bytes.AsSpan(^6);
            BinaryPrimitives.WriteInt32LittleEndian(offset, BinaryPrimitives.ReadInt32LittleEndian(offset) + extra.Length);
        }
        var host = new MockFileSystem();
        host.AddFile("/t.zip", bytes);
        return host;
    }

    private static Task<int> RunAsync(MockFileSystem host, string flags) =>
        Assert.IsAssignableFrom<IShellTool>(Unzip.TryParse(BuildInvocation("unzip", [..flags.Split(' '), "t.zip"])))
            .ExecuteAsync(host, CancellationToken.None);
}
