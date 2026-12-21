namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class CutTestsEndToEnd
{
    [Fact]
    public async Task Cut_AcceptanceCasesWorkThroughBasicShellHost()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/data.tsv", "alpha\tbravo\none\ttwo\n"),
            ("/data.csv", "a,b,c\n1,2,3\n"),
            ("/data.txt", "abcdefghi\n")
        ]);

        await using var fields = await EndToEndHarness.RunScriptAsync("cut -f1 /data.tsv", tree);
        await using var csv = await EndToEndHarness.RunScriptAsync("cut -d, -f1,3 /data.csv", tree);
        await using var chars = await EndToEndHarness.RunScriptAsync("cut -c1-8 /data.txt", tree);

        Assert.Equal(0, fields.ExitCode);
        Assert.Equal("alpha\none\n", fields.StdOut);
        Assert.Equal(0, csv.ExitCode);
        Assert.Equal("a,c\n1,3\n", csv.StdOut);
        Assert.Equal(0, chars.ExitCode);
        Assert.Equal("abcdefgh\n", chars.StdOut);
    }

    [Fact]
    public async Task Cut_ReadsPipelineInput()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/data.csv", "a,b,c\n1,2,3\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("cat /data.csv | cut -d, -f2", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("b\n2\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Cut_DiagnosticsDoNotBecomeCommandNotFound()
    {
        var tree = EndToEndHarness.BuildTree([]);

        await using var malformed = await EndToEndHarness.RunScriptAsync("cut -f0", tree);
        await using var missing = await EndToEndHarness.RunScriptAsync("still_missing", tree);

        Assert.Equal(1, malformed.ExitCode);
        Assert.Equal("cut: invalid field list '0'\n", malformed.StdErr);
        Assert.Equal(127, missing.ExitCode);
        Assert.Equal("still_missing: command not found\n", missing.StdErr);
    }
}
