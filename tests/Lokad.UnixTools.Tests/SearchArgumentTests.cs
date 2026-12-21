using Lokad.UnixTools.Tests.EndToEnd;

namespace Lokad.UnixTools.Tests;

public sealed class SearchArgumentTests
{
    [Theory]
    [InlineData("grep -n😀 alpha /file")]
    [InlineData("grep -nn😀 alpha /file")]
    [InlineData("rg -i😀 alpha /file")]
    [InlineData("rg -is😀 alpha /file")]
    [InlineData("grep -e '-😁' -n😀 '-😃' /file")]
    [InlineData("rg -g '-😁' -i😀 alpha /file")]
    public async Task GeneratedOptions_ReportCompleteUnicodeNamesWithoutAbortingTheShell(string command)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            command + "; printf 'after:%s\\n' \"$?\"",
            EndToEndHarness.BuildTree([("/file", "alpha\n")]));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("after:2\n", result.StdOut);
        Assert.Equal(command.Split(' ', 2)[0] + ": unknown short option `-😀`\n", result.StdErr);
    }

    [Theory]
    [InlineData("grep -e '-n😀' /file", "-n😀\n")]
    [InlineData("grep -e-n😀 /file", "-n😀\n")]
    [InlineData("grep -- '-n😀' /file", "-n😀\n")]
    [InlineData("rg -- '-i😀' /file", "/file:-i😀\n")]
    [InlineData("rg -f '-i😀' /file", "/file:-n😀\n")]
    public async Task GeneratedOptions_KeepUnicodeValuesAndLiteralOperands(string command, string expected)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(command, EndToEndHarness.BuildTree([
            ("/file", "-n😀\n-i😀\n"), ("/-n😀", "alpha\n"), ("/-i😀", "-n😀\n")]));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }
}
