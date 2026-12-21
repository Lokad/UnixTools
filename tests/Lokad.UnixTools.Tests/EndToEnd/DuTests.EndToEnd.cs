namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class DuTestsEndToEnd
{
    [Theory]
    [InlineData("-h")]
    [InlineData("--human-readable")]
    public async Task HumanReadable_ReportsFileSizes(string option)
    {
        var tree = EndToEndHarness.BuildTree([
            ("/data/a.csv", new string('a', 4096)), ("/data/b.csv", "small")]);

        await using var result = await EndToEndHarness.RunScriptAsync($"du {option} /data/a.csv /data/b.csv", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal("4.0K\t/data/a.csv\n5\t/data/b.csv\n", result.StdOut);
    }

    [Theory]
    [InlineData("du -sh /data", "/data")]
    [InlineData("du -hs /data", "/data")]
    [InlineData("cd /data; du -s --human-readable", ".")]
    public async Task HumanReadable_SummarizesNestedDirectories(string command, string path)
    {
        var tree = EndToEndHarness.BuildTree([
            ("/data/a.csv", new string('a', 4096)), ("/data/sub/b.csv", new string('b', 2048))]);

        await using var result = await EndToEndHarness.RunScriptAsync(command, tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal($"6.0K\t{path}\n", result.StdOut);
    }

    [Fact]
    public async Task HumanReadable_FormatsTheGrandTotalAfterSummingBytes()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/data/a.csv", new string('a', 512)), ("/data/b.csv", new string('b', 512))]);

        await using var result = await EndToEndHarness.RunScriptAsync("du -ch /data/a.csv /data/b.csv", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal("512\t/data/a.csv\n512\t/data/b.csv\n1.0K\ttotal\n", result.StdOut);
    }

    [Fact]
    public async Task HumanReadable_PreservesDepthFiltering()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/data/a.csv", new string('a', 4096)), ("/data/sub/b.csv", new string('b', 2048))]);

        await using var result = await EndToEndHarness.RunScriptAsync("du -ah --max-depth 1 /data", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal("4.0K\t/data/a.csv\n2.0K\t/data/sub\n6.0K\t/data\n", result.StdOut);
    }
}
