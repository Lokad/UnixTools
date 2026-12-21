namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class TreeTestsEndToEnd
{
    [Fact]
    public async Task PipelineReceivesUndecoratedRelativePathsAndQuotedPatterns()
    {
        var tree = EndToEndHarness.BuildTree([("/src/d/a.cs", ""), ("/src/b.md", ""), ("/src/c.txt", "")]);

        await using var result = await EndToEndHarness.RunScriptAsync(
            "cd src && tree -if --noreport -P '*.cs|*.md' | tail -n 2", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("./d\n./d/a.cs\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("file", 0, "file  [error opening dir]\n\n0 directories, 1 file\n")]
    [InlineData("missing d file", 2, "missing  [error opening dir]\nd\nx\nfile  [error opening dir]\n\n1 directory, 2 files\n")]
    public async Task ReportsNonDirectoryOperandsOnStdoutAndContinues(string operands, int status, string expected)
    {
        var tree = EndToEndHarness.BuildTree([("/d/x", ""), ("/file", "")]);

        await using var result = await EndToEndHarness.RunScriptAsync("tree -i " + operands, tree);

        Assert.Equal(status, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }
}
