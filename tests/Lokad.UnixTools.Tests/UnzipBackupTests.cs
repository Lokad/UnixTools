using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class UnzipBackupTests
{
    [Theory]
    [InlineData("-B", false)]
    [InlineData("-BB", false)]
    [InlineData("-oB", true)]
    [InlineData("-B -o", true)]
    [InlineData("-B -n", false)]
    [InlineData("-B --B -B", false)]
    [InlineData("-B -o --o", false)]
    [InlineData("-uB -n", false)]
    public async Task BackupChoosesTheFirstFreeNumberUnlessOverwriting(string flags, bool replace)
    {
        var host = ZipTestHelpers.Archive("a", "new\r\n"u8, 3, false);
        host.AddFile("/a", "old", DateTimeOffset.UnixEpoch);
        host.AddFile("/a~", "previous");
        host.AddFile("/a~1", "occupied");
        var tool = Assert.IsType<Unzip>(Unzip.TryParse(BuildInvocation("unzip",
            ["-qqaa", .. flags.Split(' '), "t.zip"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("new\n", host.ReadFile("/a"));
        Assert.Equal(replace ? "old" : "previous", host.ReadFile("/a~"));
        Assert.Equal("occupied", host.ReadFile("/a~1"));
        Assert.Equal(!replace, host.FileExists("/a~2"));
        if (!replace)
            Assert.Equal("old", host.ReadFile("/a~2"));
        Assert.False(host.FileExists("/a.unzip-tmp"));
        Assert.False(host.FileExists("/a~.undo"));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-BB --B -n")]
    [InlineData("-Bu")]
    [InlineData("-Bf")]
    public async Task ReversalAndFreshnessCanPreventBackup(string flags)
    {
        var host = ZipTestHelpers.Archive("a", "new"u8, 3, false);
        host.AddFile("/a", "old", new DateTimeOffset(2024, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var tool = Assert.IsType<Unzip>(Unzip.TryParse(BuildInvocation("unzip", [.. flags.Split(' '), "t.zip"])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("old", host.ReadFile("/a"));
        Assert.False(host.FileExists("/a~"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task BadCrcLeavesBothEarlierVersionsIntact()
    {
        var host = new MockFileSystem();
        host.AddFile("/t.zip", ZipTestHelpers.BadCrcArchive());
        host.AddFile("/a", "old");
        host.AddFile("/a~", "previous");
        var tool = Assert.IsType<Unzip>(Unzip.TryParse(BuildInvocation("unzip", "-Bo", "t.zip")));
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("old", host.ReadFile("/a"));
        Assert.Equal("previous", host.ReadFile("/a~"));
        Assert.False(host.FileExists("/a.unzip-tmp"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task ProtectsTheArchiveChosenByExtensionFallback()
    {
        var host = ZipTestHelpers.Archive("t.zip", "new"u8, 3, false);
        var original = host.ReadFileBytes("/t.zip");
        var tool = Assert.IsType<Unzip>(Unzip.TryParse(BuildInvocation("unzip", "-Bo", "t")));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(original, host.ReadFileBytes("/t.zip"));
        Assert.False(host.FileExists("/t.zip~"));
        Assert.Equal(0, host.OpenFileCount);
    }
}
