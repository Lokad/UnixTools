namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class VerboseFileTestsEndToEnd
{
    [Fact]
    public async Task MakeParentsReportsOnlyNewComponentsInOperandSpelling()
    {
        var tree = EndToEndHarness.BuildTree(["/cwd/existing"], []);
        await using var result = await EndToEndHarness.RunScriptAsync(
            "cd cwd; mkdir -pvv --verbose './existing//a b/c/' existing/'a b'/c", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("mkdir: created directory './existing//a b'\n" +
            "mkdir: created directory './existing//a b/c/'\n", result.StdOut);
        Assert.Empty(result.StdErr);
        Assert.True(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/cwd/existing/a b/c"));
    }

    [Fact]
    public async Task RecursiveRemoveReportsOnlySuccessfulEffectsInPostorder()
    {
        var tree = EndToEndHarness.BuildTree([("/d/sub/a b", "data")]);
        await using var result = await EndToEndHarness.RunScriptAsync(
            "rm -rvfv --verbose missing d/", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("removed 'd/sub/a b'\nremoved directory 'd/sub'\nremoved directory 'd/'\n", result.StdOut);
        Assert.Empty(result.StdErr);
        Assert.False(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/d"));
    }

    [Fact]
    public async Task RemovingParentsStopsAtNonemptyDirectoryThenTriesTheNextOperand()
    {
        var tree = EndToEndHarness.BuildTree(["/d/leaf", "/last"], [("/d/keep", "")]);
        await using var result = await EndToEndHarness.RunScriptAsync(
            "rmdir -pv --verbose --ignore-fail-on-non-empty --ignore-fail-on-non-empty d/leaf/ missing last", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("rmdir: removing directory, 'd/leaf/'\nrmdir: removing directory, 'd'\n" +
            "rmdir: removing directory, 'missing'\nrmdir: removing directory, 'last'\n", result.StdOut);
        Assert.Equal("rmdir: missing: No such file or directory\n", result.StdErr);
        Assert.True(await EndToEndHarness.FileExistsAsync(result.Host, "/d/keep"));
        Assert.False(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/d/leaf"));
        Assert.False(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/last"));
    }
}
