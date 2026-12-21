namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class UniqTestsEndToEnd
{
    [Fact]
    public async Task Uniq_RemovesDuplicates()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "a\na\nb\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("uniq /file.txt", tree);

        Assert.Equal("a\nb\n", result.StdOut);
    }

    [Fact]
    public async Task Uniq_CountsDuplicates()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "a\na\nb\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("uniq -c /file.txt", tree);

        Assert.Equal("      2 a\n      1 b\n", result.StdOut);
    }

    [Fact]
    public async Task Uniq_OnlyDuplicates()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "a\na\nb\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("uniq -d /file.txt", tree);

        Assert.Equal("a\n", result.StdOut);
    }

    [Fact]
    public async Task Uniq_OnlyUnique()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "a\na\nb\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("uniq -u /file.txt", tree);

        Assert.Equal("b\n", result.StdOut);
    }

    [Fact]
    public async Task Uniq_IgnoreCase()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "A\na\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("uniq -i /file.txt", tree);

        Assert.Equal("A\n", result.StdOut);
    }
}
