namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class TeeTestsEndToEnd
{
    [Theory]
    [InlineData("tee --unknown", "tee")]
    public async Task InvalidOperands_ReturnCommandDiagnostics(string script, string command)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([]));

        Assert.NotEqual(0, result.ExitCode);
        Assert.StartsWith(command + ":", result.StdErr);
    }

    [Fact]
    public async Task Tee_CopiesBinaryInputWithoutWaitingForNewlines()
    {
        var input = new byte[] { 0, 1, 2, (byte)'x', (byte)'\n', 0xFF, 0x80 };
        await using var result = await EndToEndHarness.RunScriptAsync(
            "tee /copy > /mirror",
            EndToEndHarness.BuildTree([]),
            input);

        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(input, await EndToEndHarness.ReadFileBytesAsync(result.Host, "/copy"));
        Assert.Equal(input, await EndToEndHarness.ReadFileBytesAsync(result.Host, "/mirror"));
    }

    [Fact]
    public async Task Tee_AppendsAndStreamsThroughAPipeline()
    {
        var content = new string('x', 400_000) + "\n";
        var tree = EndToEndHarness.BuildTree([("/source", content)]);

        await using var result = await EndToEndHarness.RunScriptAsync(
            "cat /source | tee /copy > /mirror",
            tree);

        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(content, await EndToEndHarness.ReadFileAsync(result.Host, "/copy"));
        Assert.Equal(content, await EndToEndHarness.ReadFileAsync(result.Host, "/mirror"));

        await using var appended = await EndToEndHarness.RunScriptAsync(
            "echo tail | tee -a /copy > /dev/null; tail -n 1 /copy",
            result.Host);
        Assert.Equal("tail\n", appended.StdOut);
        Assert.Equal(0, appended.ExitCode);
    }

    [Fact]
    public async Task Tee_AppendsOncePerRepeatedDestinationOperand()
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "echo copy | tee -a /output ./output > /dev/null; cat /output",
            EndToEndHarness.BuildTree([("/output", "start\n")]));

        Assert.Equal("start\ncopy\ncopy\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
        Assert.Equal(0, result.ExitCode);
    }
}
