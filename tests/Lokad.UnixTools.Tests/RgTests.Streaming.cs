using Lokad.ContentAddr;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Tools.Rg;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    [Fact]
    public async Task Rg_PrefetchesSmallFilesWithoutReorderingOutput()
    {
        var store = new MemoryStore();
        var content = "hit\n"u8.ToArray();
        var inner = store[(await store.WriteAsync(content, CancellationToken.None)).Hash];
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stream = new OutputSearchStream(content, failOnClose: false) { ReadGate = release.Task };
        var large = new ObservedBlob(inner, delayOpen: false) { ContentStream = stream };
        var small = new ObservedBlob(inner, delayOpen: false);
        await using var fileSystem = new RgTestHost(TreeSource.Source(
            TreeSource.BlobFile("large", 1024 * 1024, large),
            TreeSource.File("inline", content),
            TreeSource.BlobFile("small", content.Length, small)));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var search = fileSystem.Host.RunAsync("rg hit /large /inline /small", cancellation.Token);
        try
        {
            await stream.ReadStarted.Task.WaitAsync(cancellation.Token);
            Assert.Equal(1, small.OpenCount);
            Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdOut));
        }
        finally
        {
            release.TrySetResult();
            await search;
        }

        Assert.Equal(0, (await search).ExitCode);
        Assert.Equal("/large:hit\n/inline:hit\n/small:hit\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(1, stream.CloseCount);
    }

    [Theory]
    [InlineData(OutputInputKind.Inline)]
    [InlineData(OutputInputKind.SmallBlob)]
    [InlineData(OutputInputKind.LargeBlob)]
    public async Task Rg_MaxCountRetainsContextAcrossReadBatches(OutputInputKind kind)
    {
        await using var fileSystem = await OutputInputAsync(kind,
            string.Concat(Enumerable.Repeat("miss\n", 255)) + "before\nhit\nhit\nafter\nunread\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-I", "-n", "-m1", "-C2", "hit", "/input")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Equal("255-miss\n256-before\n257:hit\n258:hit\n259-after\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-Fn", "a", "1:a\n2:aa\n")]
    [InlineData("-Fnv", "x", "1:a\n2:aa\n")]
    [InlineData("-Fno", "a", "1:a\n2:a\n2:a\n")]
    [InlineData("-Fn --column", "a", "1:1:a\n2:1:aa\n")]
    public async Task Rg_TrailingMatchDoesNotExtendTheMaxCountWindow(string flags, string pattern, string output)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("a\naa\na\nx\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            [..flags.Split(' '), "-m1", "-A1", pattern, "-"])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-F", false)]
    [InlineData("-F", true)]
    [InlineData("-P", false)]
    [InlineData("-P", true)]
    public async Task Rg_RejectsInvalidPatternBytesBeforeMatching(string mode, bool zeroMatches)
    {
        await using var fileSystem = new RgTestHost(TreeSource.Source(TreeSource.File("patterns", new byte[] { 0xff, (byte)'\n' })));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", zeroMatches
            ? [mode, "-m0", "-f", "/patterns", "/missing"] : [mode, "-f", "/patterns", "/missing"])));

        Assert.Equal(2, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Equal("rg: pattern 1: found invalid UTF-8 in pattern at byte offset 0\n", fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rg_ZeroMatchesDoesNotCompileOrSearch(bool patternFile)
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/patterns", "(\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", patternFile
            ? ["-m0", "-f", "/patterns", "/missing"] : ["-m0", "(", "/missing"])));

        Assert.Equal(1, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("x", true)]
    [InlineData("(?<=.)x", false)]
    [InlineData("\\x{FFFD}x", false)]
    public async Task Rg_RegexKeepsMalformedBytesDistinctFromUnicode(string pattern, bool matches)
    {
        await using var fileSystem = new RgTestHost();
        fileSystem.Host.SetStandardInput(new byte[] { 0xff, (byte)'x', (byte)'\n' });
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-Po", pattern, "-")));

        Assert.Equal(matches ? 0 : 1, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Equal(matches ? "x\n" : "", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }
}
