namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class CatTestsEndToEnd
{
    [Fact]
    public async Task Cat_PrintsFileContents()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "hello\nworld\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("cat /file.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("hello\nworld\n", result.StdOut);
    }

    [Fact]
    public async Task Cat_NumberLines()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "a\nb\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("cat -n /file.txt", tree);

        Assert.Equal("     1\ta\n     2\tb\n", result.StdOut);
    }

    [Fact]
    public async Task Cat_NumberNonBlank()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "a\n\nb\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("cat -b /file.txt", tree);

        Assert.Equal("     1\ta\n\n     2\tb\n", result.StdOut);
    }

    [Fact]
    public async Task Cat_SqueezesBlankLines()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "a\n\n\nb\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("cat -s /file.txt", tree);

        Assert.Equal("a\n\nb\n", result.StdOut);
    }

    [Fact]
    public async Task Cat_ShowsNonPrinting()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "a\tb\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("cat -A /file.txt", tree);

        Assert.Equal("a^Ib$\n", result.StdOut);
    }
}
