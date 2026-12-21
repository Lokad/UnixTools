namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class SortCheckTests
{
    [Theory]
    [InlineData("-c", "a\nb\nc\n", 0, "")]
    [InlineData("-c -c", "a\nc\nb\na\n", 1, "sort: -:3: disorder: b\n")]
    [InlineData("-C", "b\na\n", 1, "")]
    [InlineData("--check=silent -C", "b\na\n", 1, "")]
    [InlineData("--check=quiet", "b\na", 1, "")]
    [InlineData("--check -k1,1", "x z\nx a\n", 1, "sort: -:2: disorder: x a\n")]
    [InlineData("-sc -k1,1", "x z\nx a\n", 0, "")]
    [InlineData("-uc -k1,1", "x a\nx z\n", 1, "sort: -:2: disorder: x z\n")]
    [InlineData("-cz", "b\0a\0", 1, "sort: -:2: disorder: a\0")]
    [InlineData("-nc", "2\n10\n", 0, "")]
    [InlineData("-Vcu", "v1\nv01\n", 1, "sort: -:2: disorder: v01\n")]
    [InlineData("-rc", "b\na\n", 0, "")]
    public async Task CheckReportsOnlyFirstDisorderAccordingToSelectedKeys(
        string options, string input, int code, string diagnostic)
    {
        await using var result = await EndToEndHarness.RunScriptAsync($"sort {options} -", EndToEndHarness.BuildTree([]),
            System.Text.Encoding.UTF8.GetBytes(input));

        Assert.Equal(code, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Equal(diagnostic, result.StdErr);
    }

    [Theory]
    [InlineData("-cC")]
    [InlineData("-C --check")]
    [InlineData("-c -o /a")]
    [InlineData("-o /a -C")]
    [InlineData("-o /a -o /b")]
    [InlineData("-c /a /b")]
    public async Task ConflictsFailBeforeInputOrOutput(string options)
    {
        await using var result = await EndToEndHarness.RunScriptAsync($"sort {options}", EndToEndHarness.BuildTree([]));
        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.NotEmpty(result.StdErr);
        Assert.DoesNotContain("No such file", result.StdErr);
    }

    [Fact]
    public async Task ExplicitDashReadsStandardInputAndDotSlashDashIsAFile()
    {
        await using var result = await EndToEndHarness.RunScriptAsync("sort - ./- - /a",
            EndToEndHarness.BuildTree([("/-", "c\n"), ("/a", "a\n")]), "b\n"u8.ToArray());

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("a\nb\nc\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("sort /a -o /a --output=/a && cat /a")]
    [InlineData("sort -o- /a && cat ./-")]
    public async Task OutputCanReplaceInputOrUseLiteralDash(string command)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(command, EndToEndHarness.BuildTree([("/a", "b\na\n")]));
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("a\nb\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }
}
