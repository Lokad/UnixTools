namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class TrTestsEndToEnd
{
    [Fact]
    public async Task Tr_UppercasesPipelineInput()
    {
        var tree = EndToEndHarness.BuildTree([]);

        await using var result = await EndToEndHarness.RunScriptAsync(
            "tr '[:lower:]' '[:upper:]'",
            tree,
            "hello Lokad\n"u8.ToArray());

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("HELLO LOKAD\n", result.StdOut);
    }

    [Fact]
    public async Task Tr_ComplementSqueezeSplitsWords()
    {
        var tree = EndToEndHarness.BuildTree([]);

        await using var result = await EndToEndHarness.RunScriptAsync(
            "tr -cs '[:alnum:]' '[\\n*]'",
            tree,
            "abc--123   def"u8.ToArray());

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("abc\n123\ndef", result.StdOut);
    }

    [Fact]
    public async Task Tr_IsAvailableThroughBasicShellHost()
    {
        var tree = EndToEndHarness.BuildTree([]);

        await using var result = await EndToEndHarness.RunScriptAsync("echo abc | tr a-z A-Z", tree);

        Assert.Equal("ABC\n", result.StdOut);
    }
}
