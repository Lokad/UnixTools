namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class ChmodTestsEndToEnd
{
    [Fact]
    public async Task Chmod_ValidatesEveryOperandAndDoesNotMutateFiles()
    {
        var tree = EndToEndHarness.BuildTree(
            ["/directory"],
            [("/one", "one"), ("/two", "two")]);

        await using var result = await EndToEndHarness.RunScriptAsync(
            "chmod +x /one /missing /directory /two",
            tree);

        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal(
            "chmod: cannot access '/missing': No such file or directory\n"
            + "chmod: cannot access '/directory': Is a directory\n",
            result.StdErr);
        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Host.FileTree.GetDiff().Changes);
    }

    [Fact]
    public async Task Chmod_AllRegularFilesSucceedsWithoutMutation()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/one", "one"),
            ("/two", "two")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("chmod +x -- /one /two", tree);

        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.Host.FileTree.GetDiff().Changes);
    }

    [Theory]
    [InlineData("chmod", "chmod: missing operand\n", 1)]
    [InlineData("chmod +x", "chmod: missing operand after '+x'\n", 1)]
    [InlineData("chmod 755 /file", "chmod: unsupported mode '755'\n", 2)]
    [InlineData("chmod u+x /file", "chmod: unsupported mode 'u+x'\n", 2)]
    [InlineData("chmod -R +x /file", "chmod: unknown short option `-R`\n", 2)]
    [InlineData("chmod -x /file", "chmod: unknown short option `-x`\n", 2)]
    public async Task Chmod_UnsupportedSurfaceFailsClearly(
        string script,
        string expectedError,
        int expectedExitCode)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            script,
            EndToEndHarness.BuildTree([("/file", "data")]));

        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal(expectedError, result.StdErr);
        Assert.Equal(expectedExitCode, result.ExitCode);
    }
}
