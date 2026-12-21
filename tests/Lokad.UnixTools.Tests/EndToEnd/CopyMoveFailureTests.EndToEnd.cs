namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class CopyMoveFailureTestsEndToEnd
{
    [Theory]
    [InlineData("cp -r")]
    [InlineData("cp -rn")]
    [InlineData("mv")]
    public async Task RecursiveFailuresUseRedirectedStderrAndKeepMoveSources(string command)
    {
        var tree = EndToEndHarness.BuildTree(["/dest/src/bad"], [
            ("/src/bad", "keep"), ("/src/good", "copy"), ("/later", "later copy")]);

        await using var result = await EndToEndHarness.RunScriptAsync($"{command} /src /later /dest 2>/errors", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Empty(result.StdErr);
        Assert.Equal(command == "mv" ? "mv: /dest/src: Directory not empty\n" : "cp: /dest/src/bad: Is a directory\n",
            await EndToEndHarness.ReadFileAsync(result.Host, "/errors"));
        Assert.Equal("keep", await EndToEndHarness.ReadFileAsync(result.Host, "/src/bad"));
        Assert.Equal("copy", await EndToEndHarness.ReadFileAsync(result.Host, "/src/good"));
        if (command == "mv")
            Assert.False(await EndToEndHarness.FileExistsAsync(result.Host, "/dest/src/good"));
        else
            Assert.Equal("copy", await EndToEndHarness.ReadFileAsync(result.Host, "/dest/src/good"));
        Assert.Equal("later copy", await EndToEndHarness.ReadFileAsync(result.Host, "/dest/later"));
        Assert.Equal(command != "mv", await EndToEndHarness.FileExistsAsync(result.Host, "/later"));
    }
}
