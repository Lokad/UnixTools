using System.Formats.Tar;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed partial class TarTests
{
    [Theory]
    [InlineData("", "a b\tx\nz\\", "a b\\tx\\nz\\\\\n")]
    [InlineData("--quoting-style=escape", "a b\"c", "a b\"c\n")]
    [InlineData("--quoting-style=literal", "a\nb", "a\nb\n")]
    [InlineData("--quoting-style=shell", "a\tb", "'a\tb'\n")]
    [InlineData("--quoting-style=shell", "plain", "plain\n")]
    [InlineData("--quoting-style=literal --quoting-style=c", "a\"b\n", "\"a\\\"b\\n\"\n")]
    public async Task QuotingOnlyChangesReportedNames(string flags, string name, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/t", ListingFixture(name));
        var command = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar",
            ["-tf", "t", ..flags.Split(' ', StringSplitOptions.RemoveEmptyEntries), name])));

        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("--utc --utc", "abc/def           0 2023-11-14 22:13 a\\tb\n")]
    [InlineData("-v --numeric-owner --numeric-owner", "42/23             0 2023-11-14 22:13 a\\tb\n")]
    [InlineData("--utc --full-time", "abc/def           0 2023-11-14 22:13:20 a\\tb\n")]
    public async Task ListingSelectsOwnerNamesAndUtcDetail(string flags, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/t", ListingFixture("a\tb"));
        var command = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", ["-tf", "t", ..flags.Split(' ')])));
        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("-rw-r--r-- " + expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task InvalidQuotingStyleIsNotRepairedByALaterOption()
    {
        var host = new MockFileSystem();
        var command = Tar.TryParse(Invocation("tar", "-tf", "t", "--quoting-style=bad", "--quoting-style=c"));
        Assert.NotNull(command);
        Assert.Equal(2, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("bad", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.ResolutionBatches);
    }

    private static byte[] ListingFixture(string name)
    {
        using var buffer = new MemoryStream();
        using (var writer = new TarWriter(buffer, TarEntryFormat.Ustar, leaveOpen: true))
            writer.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, name)
            {
                Uid = 42, Gid = 23, UserName = "abc", GroupName = "def",
                Mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead,
                ModificationTime = DateTimeOffset.FromUnixTimeSeconds(1700000000)
            });
        return buffer.ToArray();
    }
}
