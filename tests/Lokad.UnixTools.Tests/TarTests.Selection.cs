using System.Formats.Tar;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed partial class TarTests
{
    [Theory]
    [InlineData("-tf", "a", "missing", "a\n")]
    [InlineData("-xf", "a", "missing", "")]
    [InlineData("-tf", "a", "a", "a\n")]
    [InlineData("-tf", "d", "d/b", "d/\nd/b\n")]
    [InlineData("-xf", "d/", "d/b", "")]
    [InlineData("-tf", "d/b", "d", "d/\nd/b\n")]
    public async Task MemberSelection_CreditsTheFirstRequestAndPreservesEarlierEffects(
        string option, string first, string second, string stdout)
    {
        var host = new MockFileSystem();
        host.AddFile("/t", await SelectionArchiveAsync());
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", option, "t", first, second)));
        var missing = second != "d";
        Assert.Equal(missing ? 2 : 0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(stdout, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(missing ? $"tar: {second}: Not found in archive\ntar: Exiting with failure status due to previous errors\n" : "",
            host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(option == "-xf" && first == "a", host.FileExists("/a"));
        Assert.Equal(option == "-xf" && first == "d/", host.FileExists("/d/b"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-tf")]
    [InlineData("-xf")]
    public async Task MemberSelection_DiagnosesAllAbsentNamesInOrder(string option)
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes(await SelectionArchiveAsync());
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", option, "-", "x", "/a", "./a")));
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("tar: x: Not found in archive\ntar: /a: Not found in archive\ntar: ./a: Not found in archive\n" +
            "tar: Exiting with failure status due to previous errors\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.False(host.FileExists("/a"));
    }

    private static async Task<byte[]> SelectionArchiveAsync()
    {
        using var a = new MemoryStream("A"u8.ToArray());
        using var b = new MemoryStream("B"u8.ToArray());
        return await CreateArchiveAsync(
            new PaxTarEntry(TarEntryType.RegularFile, "a") { DataStream = a },
            new PaxTarEntry(TarEntryType.Directory, "d/"),
            new PaxTarEntry(TarEntryType.RegularFile, "d/b") { DataStream = b });
    }
}
