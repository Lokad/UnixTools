using Lokad.UnixTools.Tests.EndToEnd;

namespace Lokad.UnixTools.Tests;

public sealed class FindQuitTests
{
    [Theory]
    [InlineData("find /first /second -type f -print -quit", "/first/nested/needle\n")]
    [InlineData("find /first /second -print -quit", "/first\n")]
    [InlineData("find /first -quit", "")]
    [InlineData("find /first -quit -print", "")]
    [InlineData("find /first ! -quit -o -print", "")]
    [InlineData("find /first -quit -printf '%F'", "")]
    [InlineData("find /first -name absent -quit", "")]
    [InlineData("find /first -name absent -quit -o -name needle", "/first/nested/needle\n")]
    [InlineData("find /first -name '*' -o -quit", "/first\n/first/nested\n/first/nested/needle\n/first/sibling\n")]
    [InlineData("find /first -mindepth 1 -print -quit", "/first/nested\n")]
    [InlineData("find /first -type f -exec echo {} + -quit", "/first/nested/needle\n")]
    [InlineData("find /first -type f -exec echo {} + -exec echo {} + -quit", "/first/nested/needle\n/first/nested/needle\n")]
    [InlineData("find /first/nested/needle /first/sibling -exec echo {} + -name sibling -quit", "/first/nested/needle /first/sibling\n")]
    public async Task QuitStopsOnlyWhenEvaluatedAndFlushesPendingCommands(string script, string expectedOutput)
    {
        var tree = EndToEndHarness.BuildTree([
            ("/first/nested/needle", ""),
            ("/first/sibling", ""),
            ("/second/needle", "")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync(script, tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal(expectedOutput, result.StdOut);
    }

    [Fact]
    public async Task FirstMatchCanBePassedToAnotherCommand()
    {
        var tree = EndToEndHarness.BuildTree([("/clean/sample.sample", "payload")]);

        await using var result = await EndToEndHarness.RunScriptAsync(
            "cat \"$(find /clean -maxdepth 1 -name 'sample.sample' -print -quit)\"", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal("payload", result.StdOut);
    }

    [Theory]
    [InlineData("-delete -quit", false)]
    [InlineData("-quit -delete", true)]
    public async Task QuitPreservesDirectoryActionOrder(string expression, bool remains)
    {
        var tree = EndToEndHarness.BuildTree(["/empty"], []);

        await using var result = await EndToEndHarness.RunScriptAsync("find /empty " + expression, tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Empty(result.StdErr);
        Assert.Equal(remains, await EndToEndHarness.DirectoryExistsAsync(result.Host, "/empty"));
    }

    [Theory]
    [InlineData("-delete -print -quit", "/tree/nested/first\n", false)]
    [InlineData("-print -quit -delete", "/tree/nested/first\n", true)]
    [InlineData("-exec echo {} + -delete -quit", "/tree/nested/first\n", false)]
    [InlineData("-name first -delete -o -name nested -delete -print -quit", "/tree/nested\n", false)]
    public async Task QuitAfterDeleteLeavesAncestorsSiblingsAndLaterRoots(string expression, string expectedOutput, bool firstRemains)
    {
        var tree = EndToEndHarness.BuildTree([
            ("/tree/nested/first", ""),
            ("/tree/sibling", ""),
            ("/later/last", "")
        ]);

        // The sibling may be enumerated first. Only the nested branch is
        // eligible for the actions, independently of host directory order.
        await using var result = await EndToEndHarness.RunScriptAsync(
            "find /tree /later ! -name sibling \\( " + expression + " \\)", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal(expectedOutput, result.StdOut);
        Assert.True(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/tree"));
        Assert.True(await EndToEndHarness.FileExistsAsync(result.Host, "/tree/sibling"));
        Assert.True(await EndToEndHarness.FileExistsAsync(result.Host, "/later/last"));
        Assert.Equal(firstRemains, await EndToEndHarness.FileExistsAsync(result.Host, "/tree/nested/first"));
    }

    [Fact]
    public async Task DeleteFailureBeforeQuitStillFails()
    {
        var tree = EndToEndHarness.BuildTree([("/tree/child", "")]);

        await using var result = await EndToEndHarness.RunScriptAsync("find /tree -maxdepth 0 -delete -quit", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("find: cannot delete /tree:", result.StdErr);
        Assert.True(await EndToEndHarness.FileExistsAsync(result.Host, "/tree/child"));
    }

    [Theory]
    [InlineData("-prune -o -delete")]
    [InlineData("-delete -o -prune")]
    public async Task DeleteWithPruneFailsBeforeChangingTheTree(string expression)
    {
        var tree = EndToEndHarness.BuildTree([("/tree/child", "")]);

        await using var result = await EndToEndHarness.RunScriptAsync("find /tree " + expression, tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("-delete cannot be combined with -prune", result.StdErr);
        Assert.True(await EndToEndHarness.FileExistsAsync(result.Host, "/tree/child"));
    }
}
