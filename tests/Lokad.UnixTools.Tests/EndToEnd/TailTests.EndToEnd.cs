namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class TailTestsEndToEnd
{
    [Fact]
    public async Task Tail_LimitsLines()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "a\nb\nc\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("tail -n 2 /file.txt", tree);

        Assert.Equal("b\nc\n", result.StdOut);
    }

    [Fact]
    public async Task Tail_PrintsLinesFromStart()
    {
        var tree = EndToEndHarness.BuildTree([("/file.tsv", "header\na\nb\nc\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("tail -n +2 /file.tsv", tree);

        Assert.Equal("a\nb\nc\n", result.StdOut);
    }

    [Fact]
    public async Task Tail_PrintsLinesFromStartWithoutAddingTerminator()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "header\nvalue")]);

        await using var result = await EndToEndHarness.RunScriptAsync("tail -n +2 /file.txt", tree);

        Assert.Equal("value", result.StdOut);
    }

    [Fact]
    public async Task Tail_LimitsBytes()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "abcdef\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("tail -c 3 /file.txt", tree);

        Assert.Equal("ef\n", result.StdOut);
    }

    [Fact]
    public async Task Tail_FollowIsRejected()
    {
        var tree = EndToEndHarness.BuildTree([]);

        await using var result = await EndToEndHarness.RunScriptAsync("tail -f /file.txt", tree);

        Assert.Equal(2, result.ExitCode);
        Assert.Equal("tail: follow mode is not supported\n", result.StdErr);
    }
}
