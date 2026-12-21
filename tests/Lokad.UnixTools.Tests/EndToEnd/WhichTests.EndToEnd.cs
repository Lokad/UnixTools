namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class WhichTestsEndToEnd
{
    [Fact]
    public async Task Which_MissingOperandReportsDiagnostic()
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "which",
            EndToEndHarness.BuildTree([]));

        Assert.Equal(string.Empty, result.StdOut);
        Assert.StartsWith("which:", result.StdErr);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task Which_UsesBuiltInRegistryAndReportsMissingCommands()
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "which cat which dirname missing",
            EndToEndHarness.BuildTree([]));

        Assert.Equal("/usr/bin/cat\n/usr/bin/which\n/usr/bin/dirname\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task Which_ReturnsRunnableCanonicalBuiltInPaths()
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "which basename; /usr/bin/basename /a/b",
            EndToEndHarness.BuildTree([]));

        Assert.Equal("/usr/bin/basename\nb\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
        Assert.Equal(0, result.ExitCode);
    }

    [Fact]
    public async Task Which_RejectsArbitraryMissingCommandPaths()
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "which /missing/cat",
            EndToEndHarness.BuildTree([]));

        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task ArbitraryCommandPaths_DoNotInvokeSuffixMatchingBuiltIns()
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "/missing/cat /input",
            EndToEndHarness.BuildTree([("/input", "content")]));

        Assert.Equal(string.Empty, result.StdOut);
        Assert.Contains("/missing/cat", result.StdErr);
        Assert.Equal(127, result.ExitCode);
    }
}
