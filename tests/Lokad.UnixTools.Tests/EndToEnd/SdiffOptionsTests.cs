namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class SdiffOptionsTests
{
    [Theory]
    [InlineData("-w20", "same\tsame\n12345 |\tabc12\nq     <\n\n      >\tend\nlast\tlast\n")]
    [InlineData("-ss -w20 --width 020", "12345 |\tabc12\nq     <\n      >\tend\n")]
    [InlineData("--suppress-common-lines -w 30", "1234567891234 |\tabc1234567891\nq\t      <\n\t      >\tend\n")]
    [InlineData("-st -w20", "12345678 |  abc12345\nq        <\n         >  end\n")]
    [InlineData("-sw1", "|\n<\n>\n")]
    public async Task WidthSetsGutterAndTruncationForEachRow(string options, string output)
    {
        var tree = EndToEndHarness.BuildTree([
            ("/a", "same\n123456789123456789\nq\n\nlast\n"),
            ("/b", "same\nabc123456789123456789\n\nend\nlast\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync($"sdiff {options} /a /b", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(output, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-w30", "a\tb\n", "a\tc\n", "a\tb     |\ta\tc\n")]
    [InlineData("-w30 --expand-tabs", "a\tb\n", "a\tc\n", "a       b     |  a       c\n")]
    [InlineData("-w20", "a\rb\n", "r\rs\n", "a\rb     |\tr\r\ts\n")]
    [InlineData("-w20", "a\n", "\n", "a     |\n")]
    [InlineData("-w20", "a\n", "b\0\n", "Binary files /a and /b differ\n")]
    [InlineData("-w20 -a", "a\n", "b\0\n", "a     |\tb\0\n")]
    public async Task FormattingRespectsControlBytesAndBinaryMode(string options, string left, string right, string output)
    {
        var tree = EndToEndHarness.BuildTree([("/a", left), ("/b", right)]);
        await using var result = await EndToEndHarness.RunScriptAsync($"sdiff {options} /a /b", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(output, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-w0")]
    [InlineData("-w0 -w20")]
    [InlineData("-w20 -w30")]
    [InlineData("--width=-2")]
    public async Task InvalidAndConflictingWidthsFailBeforeOpeningFiles(string options)
    {
        await using var result = await EndToEndHarness.RunScriptAsync($"sdiff {options} /a /b", EndToEndHarness.BuildTree([]));
        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Contains("width", result.StdErr);
    }

    [Fact]
    public async Task SuppressingSharedStdinLeavesItUnread()
    {
        await using var result = await EndToEndHarness.RunScriptAsync("sdiff -s - - && cat",
            EndToEndHarness.BuildTree([]), "a\nb\n"u8.ToArray());
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("a\nb\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }
}
