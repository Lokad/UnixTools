namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class SortFileListTests
{
    [Theory]
    [InlineData("--files0-from=-", "a b\0-dash\0lettre-é\0")]
    [InlineData("--files0-from /missing --files0-from /list", "unused")]
    public async Task ListsAreLiteralAndUseTheLastSource(string options, string stdin)
    {
        var tree = EndToEndHarness.BuildTree([
            ("/a b", "b\n"), ("/-dash", "a\n"), ("/lettre-é", "c\n"),
            ("/list", "a b\0-dash\0lettre-é")
        ]);
        await using var result = await EndToEndHarness.RunScriptAsync($"sort {options}", tree, System.Text.Encoding.UTF8.GetBytes(stdin));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("a\nb\nc\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("--files0-from=-", "")]
    [InlineData("--files0-from=-", "a\0\0b\0")]
    [InlineData("--files0-from=-", "a\0line\nbreak\0")]
    [InlineData("--files0-from=-", "a\0-\0")]
    [InlineData("--files0-from=/names", "")]
    [InlineData("--files0-from=- a", "b\0")]
    [InlineData("-c --files0-from=-", "a\0b\0")]
    [InlineData("--files0-from=-", "a\0missing\0b\0")]
    public async Task InvalidListsProduceNoSortedRecords(string options, string stdin)
    {
        var tree = EndToEndHarness.BuildTree([("/a", "a\n"), ("/b", "b\n"), ("/names", "-\0")]);
        await using var result = await EndToEndHarness.RunScriptAsync($"sort {options}", tree, System.Text.Encoding.UTF8.GetBytes(stdin));

        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.NotEmpty(result.StdErr);
    }

    [Fact]
    public async Task InvalidHostPathDoesNotReplaceOutput()
    {
        var tree = EndToEndHarness.BuildTree([("/out", "original")]);
        await using var result = await EndToEndHarness.RunScriptAsync("sort -o /out --files0-from=- || cat /out",
            tree, new byte[] { 0xff, 0 });

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("original", result.StdOut);
        Assert.Contains("invalid UTF-8", result.StdErr);
    }
}
