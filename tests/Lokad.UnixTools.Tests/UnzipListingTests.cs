using System.IO.Compression;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class UnzipListingTests
{
    private const string Header = "Archive:  t.zip\n";
    private const string ShortRow = "        2  01-02-2024 03:04   a\n";
    private const string LongRow = "       2  Stored        2   0% 01-02-2024 03:04 486e85a5  a\n";
    private const string Standard =
        "  Length      Date    Time    Name\n---------  ---------- -----   ----\n" +
        ShortRow + "---------                     -------\n        2                     1 file\n";
    private const string Detailed =
        " Length   Method    Size  Cmpr    Date    Time   CRC-32   Name\n" +
        "--------  ------  ------- ---- ---------- ----- --------  ----\n" +
        LongRow + "--------          -------  ---                            -------\n" +
        "       2                2   0%                            1 file\n";
    private const string Summary = "No errors detected in t.zip for the 1 file tested.\n";
    private const string TestReport = Header + "    testing: a                        OK\n" + Summary;
    private const string Content = Header + " extracting: a                       \nA\n\n";

    [Theory]
    [InlineData("-l", Header + Standard)]
    [InlineData("-ql", Standard)]
    [InlineData("-qql", ShortRow)]
    [InlineData("-ll", Header + Detailed)]
    [InlineData("-l -l", Header + Detailed)]
    [InlineData("--list -l", Header + Detailed)]
    [InlineData("-v", Header + Detailed)]
    [InlineData("-qlv", Detailed)]
    [InlineData("-qqv", LongRow)]
    [InlineData("-Z1", "a\n")]
    [InlineData("-l -p", "A\n")]
    [InlineData("-p -l", "A\n")]
    [InlineData("-p -p", "A\n")]
    [InlineData("-l -t", TestReport)]
    [InlineData("-t -l", TestReport)]
    [InlineData("-lqt", Summary)]
    [InlineData("-c", Content)]
    [InlineData("-cl", Content)]
    [InlineData("-qc", "A\n")]
    [InlineData("-pc", "A\n")]
    public async Task MemberOutputReflectsModeAndQuietLevel(string flags, string expected)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = archive.CreateEntry("a", CompressionLevel.NoCompression);
            entry.LastWriteTime = new DateTimeOffset(2024, 1, 2, 3, 4, 0, TimeSpan.Zero);
            using (var member = entry.Open())
                member.Write("A\n"u8);
            archive.CreateEntry("unselected");
        }

        var host = new MockFileSystem();
        host.AddFile("/t.zip", buffer.ToArray());
        var tool = Assert.IsAssignableFrom<IShellTool>(Unzip.TryParse(BuildInvocation("unzip",
            [..flags.Split(' '), "t.zip", "a"])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.False(host.FileExists("/a"));
        Assert.False(host.FileExists("/unselected"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-p -t")]
    [InlineData("-t -p")]
    [InlineData("-ct")]
    [InlineData("-tc")]
    public async Task CannotTestAndEmitContentsInEitherOrder(string flags)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsType<Error>(Unzip.TryParse(BuildInvocation("unzip", [..flags.Split(' '), "t.zip"])));
        Assert.Equal(10, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.ResolutionBatches);
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Contains("conflicting", host.GetOutput(FileDescriptor.StdErr));
    }
}
