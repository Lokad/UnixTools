namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class UniqTestsEndToEnd
{
    [Fact]
    public async Task Uniq_CountsOnlyTheSelectedPipelineWindow()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/work/a file", "header\nz\nZ\ny\nx\n")
        ]);
        await using var result = await EndToEndHarness.RunScriptAsync(
            "cd /work && tail -n +2 \"a file\" | head -n 3 | uniq -ci", tree);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("      2 z\n      1 y\n"u8.ToArray(), result.Host.StandardOutput.Content.ToArray());
        Assert.Empty(result.Host.StandardError.Content.ToArray());
    }

    [Fact]
    public async Task Uniq_RedirectionPreservesNulTerminatedRecords()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/work/x", "")
        ]);
        await using var result = await EndToEndHarness.RunScriptAsync(
            "cd /work && printf \"a\\0a\\0b\" | uniq -z -d > matches && cat matches", tree);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("a\0"u8.ToArray(), result.Host.StandardOutput.Content.ToArray());
        Assert.Empty(result.Host.StandardError.Content.ToArray());
    }
}
