namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class HeadTestsEndToEnd
{
    [Theory]
    [InlineData(0, "|abcdef\n")]
    [InlineData(3, "abc|def\n")]
    [InlineData(20, "abcdef\n|")]
    public async Task Head_ByteLimitLeavesRemainingStandardInput(int count, string expected)
    {
        var tree = EndToEndHarness.BuildTree([]);

        await using var result = await EndToEndHarness.RunScriptAsync(
            $"head -c {count}; printf '|'; cat", tree, "abcdef\n"u8.ToArray());

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal(expected, result.StdOut);
    }

    [Fact]
    public async Task Head_LimitsLines()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "a\nb\nc\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("head -n 2 /file.txt", tree);

        Assert.Equal("a\nb\n", result.StdOut);
    }

    [Fact]
    public async Task Head_LimitsBytes()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "abcdef\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("head -c 3 /file.txt", tree);

        Assert.Equal("abc", result.StdOut);
    }

    [Fact]
    public async Task Head_LegacyNumericOptionLimitsLines()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "a\nb\nc\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("head -1 /file.txt", tree);

        Assert.Equal("a\n", result.StdOut);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Head_AttachedLineCountWorksInAPipeline()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "a\nb\nc\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("head -n 2 /file.txt | head -n1", tree);

        Assert.Equal("a\n", result.StdOut);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Head_StopsReadingAndClosesPipe()
    {
        var line = "0123456789\n";
        var largeContent = string.Concat(Enumerable.Repeat(line, 20000));
        var tree = EndToEndHarness.BuildTree([("/big.txt", largeContent)]);

        await using var result = await EndToEndHarness.RunScriptAsync("cat /big.txt | head -n 5", tree);

        Assert.Equal(string.Concat(Enumerable.Repeat(line, 5)), result.StdOut);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(string.Empty, result.StdErr);
    }
}
