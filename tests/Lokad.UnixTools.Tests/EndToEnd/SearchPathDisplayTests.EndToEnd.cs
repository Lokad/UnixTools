using System.Threading.Tasks;

namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class SearchPathDisplayTestsEndToEnd
{
    [Fact]
    public async Task Grep_RecursiveSearch_EmitsRelativePathsFromWorkingDirectory()
    {
        var tree = EndToEndHarness.BuildTree(
            ["/repo", "/repo/src"],
            [
                ("/repo/src/a.txt", "hit\n")
            ]);

        await using var result = await EndToEndHarness.RunScriptAsync("cd /repo; grep -r hit .", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("./src/a.txt:hit\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Rg_Search_EmitsRelativePathsFromWorkingDirectory()
    {
        var tree = EndToEndHarness.BuildTree(
            ["/repo", "/repo/src"],
            [
                ("/repo/src/a.txt", "hit\n")
            ]);

        await using var result = await EndToEndHarness.RunScriptAsync("cd /repo; rg -H hit ./src/a.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("./src/a.txt:hit\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }
}
