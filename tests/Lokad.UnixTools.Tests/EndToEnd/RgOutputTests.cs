namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class RgOutputTests
{
    // ripgrep 15.2.0: NUL replaces the filename separator, not the line terminator.
    [Theory]
    [InlineData("rg --files --null /dir", "/dir/A [x] & é.txt\0")]
    [InlineData("rg -l0 needle /dir", "/dir/A [x] & é.txt\0")]
    [InlineData("rg -0n needle /dir", "/dir/A [x] & é.txt\0" + "1:needle needle\n")]
    [InlineData("rg -0no needle /dir", "/dir/A [x] & é.txt\0" + "1:needle\n/dir/A [x] & é.txt\0" + "1:needle\n")]
    [InlineData("rg -0c needle /dir", "/dir/A [x] & é.txt\0" + "1\n")]
    [InlineData("rg -0co needle /dir", "/dir/A [x] & é.txt\0" + "2\n")]
    [InlineData("rg -0cnI needle /dir", "1\n")]
    [InlineData("rg -0nI needle /dir", "1:needle needle\n")]
    [InlineData("rg -0Un 'needle\\nother' /dir", "/dir/A [x] & é.txt\0" + "1:needle needle\n/dir/A [x] & é.txt\0" + "2:other\n")]
    [InlineData("rg --null -l needle /dir | xargs -0 rg -nI other", "2:other\n")]
    [InlineData("printf 'needle\\n' | rg -l0 needle", "<stdin>\0")]
    [InlineData("printf 'needle\\n' | rg -0nc needle", "1\n")]
    [InlineData("printf 'needle\\n' | rg -0nc needle - /dir", "<stdin>\0" + "1\n/dir/A [x] & é.txt\0" + "1\n")]
    public async Task NullSeparatorsComposeWithOutputModes(string script, string expected)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script,
            EndToEndHarness.BuildTree([("/dir/A [x] & é.txt", "needle needle\nother\n")]));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("--null")]
    [InlineData("-0")]
    public async Task JsonAndBinarySummariesKeepTheirOwnFormatting(string option)
    {
        var tree = EndToEndHarness.BuildTree([("/a.txt", "hit\n"), ("/b.png", "hit\0tail\n")]);
        foreach (var arguments in new[] { "--json hit /a.txt", "--json -l hit /a.txt",
                     "--json --files /a.txt", "--json hit /b.png", "hit /b.png" })
        {
            await using var baseline = await EndToEndHarness.RunScriptAsync("rg " + arguments, tree);
            await using var result = await EndToEndHarness.RunScriptAsync("rg " + option + " " + arguments, tree);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal(baseline.StdOut, result.StdOut);
            Assert.Empty(result.StdErr);
        }
    }
}
