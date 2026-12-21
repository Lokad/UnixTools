namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class TreeTestsEndToEnd
{
    [Fact]
    public async Task Tree_ListsHierarchy()
    {
        var tree = EndToEndHarness.BuildTree(
            ["/docs"],
            [("/docs/readme.txt", "readme")]);

        await using var result = await EndToEndHarness.RunScriptAsync("tree /", tree);

        Assert.Equal("/\n  docs\n    readme.txt\n", result.StdOut);
    }

    [Fact]
    public async Task Tree_LimitsDepth()
    {
        var tree = EndToEndHarness.BuildTree(
            ["/docs"],
            [("/docs/readme.txt", "readme")]);

        await using var result = await EndToEndHarness.RunScriptAsync("tree -L 1 /", tree);

        Assert.Equal("/\n  docs\n", result.StdOut);
    }

    [Fact]
    public async Task Tree_DirectoriesOnly()
    {
        var tree = EndToEndHarness.BuildTree(
            ["/docs"],
            [("/docs/readme.txt", "readme")]);

        await using var result = await EndToEndHarness.RunScriptAsync("tree -d /", tree);

        Assert.Equal("/\n  docs\n", result.StdOut);
    }

    [Fact]
    public async Task Tree_FullPath()
    {
        var tree = EndToEndHarness.BuildTree(
            ["/docs"],
            [("/docs/readme.txt", "readme")]);

        await using var result = await EndToEndHarness.RunScriptAsync("tree -f /", tree);

        Assert.Equal("/\n  /docs\n    /docs/readme.txt\n", result.StdOut);
    }

    [Fact]
    public async Task Tree_IgnoresPatterns()
    {
        var tree = EndToEndHarness.BuildTree(
            ["/docs"],
            [("/docs/readme.txt", "readme")]);

        await using var result = await EndToEndHarness.RunScriptAsync("tree -I docs /", tree);

        Assert.Equal("/\n", result.StdOut);
    }
}
