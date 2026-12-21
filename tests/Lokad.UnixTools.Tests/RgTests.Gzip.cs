using System.IO.Compression;
using System.Text;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools.Rg;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task Rg_TruncatedGzipMemberKeepsLinesAndReportsFailure(bool buffered, bool concatenated)
    {
        var governor = new MemoryGovernor(1024 * 1024);
        var host = new MockFileSystem
        {
            MemoryBudget = governor,
            PreparedReadsAreBuffered = buffered,
            PreparedReadSizeKnown = buffered
        };
        var member = GzipBytes("hit\n"u8.ToArray());
        byte[] truncated = concatenated ? [.. member, .. member[..^1]] : member[..^1];
        host.AddFile("/input.gz", truncated);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-zF", "hit", "/input.gz")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(concatenated ? "hit\nhit\n" : "hit\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("rg: /input.gz: invalid gzip data\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Fact]
    public async Task Rg_SearchZipIncludesGzipTextInRecursiveGlobSearches()
    {
        var compressed = GzipBytes("other\nhit\n"u8.ToArray())
            .Concat(GzipBytes("other\nhit\n"u8.ToArray())).ToArray();
        var source = TreeSource.Source(TreeSource.Directory("data",
            TreeSource.File("a.tsv.gz", compressed),
            TreeSource.File("b.tsv", "hit\n"),
            TreeSource.File("excluded.csv.gz", compressed)));
        await using var fileSystem = new RgTestHost(source);

        var result = await fileSystem.Host.RunAsync("rg -znF -g '*.tsv*' hit /data", CancellationToken.None);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("/data/a.tsv.gz:2:hit\n/data/a.tsv.gz:4:hit\n/data/b.tsv:1:hit\n",
            fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("--search-zip -c", "hit", "2\n")]
    [InlineData("-zUo", "hit\\nhit", "hit\nhit\n")]
    public async Task Rg_SearchZipFeedsCountAndMultilineSearches(string options, string pattern, string expected)
    {
        await using var fileSystem = new RgTestHost(TreeSource.Source(
            TreeSource.File("input.txt.gz", GzipBytes("start\nhit\nhit\nend\n"u8.ToArray()))));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation(
            "rg", ["-I", .. options.Split(' '), pattern, "/input.txt.gz"])));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Equal(expected, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_SearchZipDetectsEncodingAfterDecompression()
    {
        var content = Encoding.Unicode.GetPreamble().Concat(Encoding.Unicode.GetBytes("café\n")).ToArray();
        await using var fileSystem = new RgTestHost(TreeSource.Source(TreeSource.File("input.txt.gz", GzipBytes(content))));

        var result = await fileSystem.Host.RunAsync("rg -zn café /input.txt.gz", CancellationToken.None);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("1:café\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rg_SearchZipReportsInvalidDataAndContinues(bool noMessages)
    {
        await using var fileSystem = new RgTestHost(TreeSource.Source(
            TreeSource.File("bad.gz", "not gzip\n"), TreeSource.File("good.txt", "hit\n")));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", noMessages
            ? ["-z", "--no-messages", "hit", "/bad.gz", "/good.txt"]
            : ["-z", "hit", "/bad.gz", "/good.txt"])));

        Assert.Equal(2, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Equal("/good.txt:hit\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(noMessages ? "" : "rg: /bad.gz: invalid gzip data\n", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rg_SearchZipBoundsExpandedLineMemory(bool longLine)
    {
        const int ExpandedBytes = 4 * 1024 * 1024;
        var content = longLine ? new byte[ExpandedBytes] : Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("miss\n", ExpandedBytes / 5)));
        var governor = new MemoryGovernor(1024 * 1024);
        var host = new MockFileSystem
        {
            MemoryBudget = governor,
            PreparedReadsAreBuffered = false,
            PreparedReadSizeKnown = false
        };
        host.AddFile("/input.gz", GzipBytes(content));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-z", "absent", "/input.gz")));

        Assert.Equal(longLine ? 2 : 1, await tool.ExecuteAsync(host, CancellationToken.None));
        if (longLine)
            Assert.Contains("shared memory budget exhausted", host.GetOutput(FileDescriptor.StdErr), StringComparison.OrdinalIgnoreCase);
        else
            Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Fact]
    public async Task Rg_SearchZipReleasesInflaterAndDescriptorOnCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var governor = new MemoryGovernor(1024 * 1024);
        var host = new MockFileSystem
        {
            MemoryBudget = governor,
            PreparedReadsAreBuffered = false,
            PreparedReadSizeKnown = false,
            BeforeRead = cancellation.Cancel
        };
        host.AddFile("/input.gz", GzipBytes("hit\n"u8.ToArray()));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-z", "hit", "/input.gz")));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, cancellation.Token));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, governor.ReservedBytes);
    }

    private static byte[] GzipBytes(byte[] content)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Optimal, leaveOpen: true))
            gzip.Write(content);
        return output.ToArray();
    }
}
