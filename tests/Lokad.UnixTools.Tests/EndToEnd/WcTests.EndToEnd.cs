using Lokad.ContentAddr;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Tree;

namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class WcTestsEndToEnd
{
    [Fact]
    public async Task Wc_ByteCountsUseBlobMetadataAndRespectDevNull()
    {
        const long size = 3L * 1024 * 1024 * 1024;
        var store = new MemoryStore();
        // No content is stored: opening this blob would fail.
        var blob = store[new Hash("0123456789ABCDEF0123456789ABCDEF")];
        var tree = TreeSource.Source(
            TreeSource.BlobFile("large", size, blob),
            TreeSource.File("empty", string.Empty),
            TreeSource.Directory("dev", TreeSource.File("null", "shadowed")));

        await using var result = await EndToEndHarness.RunScriptAsync("wc -c /large /large /empty /dev/null", tree, store);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal($"{size} /large\n{size} /large\n         0 /empty\n         0 /dev/null\n{2 * size} total\n", result.StdOut);
    }

    [Fact]
    public async Task Wc_DefaultCounts()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "one two\nthree\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("wc /file.txt", tree);

        Assert.Equal(" 2  3 14 /file.txt\n", result.StdOut);
    }

    [Fact]
    public async Task Wc_CountsLinesOnly()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "a\nb\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("wc -l /file.txt", tree);

        Assert.Equal("2 /file.txt\n", result.StdOut);
    }

    [Fact]
    public async Task Wc_CountsChars()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "ab\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("wc -m /file.txt", tree);

        Assert.Equal("3 /file.txt\n", result.StdOut);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Wc_CountsLargeBlobsThroughFilesRedirectionAndPipes(bool withLineBreaks)
    {
        var input = new byte[65 * 1024 * 1024];
        Array.Fill(input, (byte)'x');
        if (withLineBreaks)
            for (var index = 4095; index < input.Length; index += 4096)
                input[index] = (byte)'\n';
        var store = new MemoryStore();
        var blob = await store.WriteAsync(input, CancellationToken.None);
        var tree = TreeSource.Source(TreeSource.BlobFile("input", input.Length, store[blob.Hash]));

        await using var result = await EndToEndHarness.RunScriptAsync(
            "wc /input; wc -c < /input; tee < /input | wc -l",
            tree, store, ReadOnlyMemory<byte>.Empty, TimeSpan.FromSeconds(30));

        var lines = withLineBreaks ? input.Length / 4096 : 0;
        var words = withLineBreaks ? lines : 1;
        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal($"{lines,8} {words,8} {input.Length} /input\n{input.Length}\n{lines}\n", result.StdOut);
    }
}
