namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class SdiffOptionsTests
{
    [Theory]
    [InlineData("-ii", "A\n", "a\n", "A\t\ta\n")]
    [InlineData("-Z", "a \n", "a\n", "a \t\ta\n")]
    [InlineData("-b", "a  b\n", "a b\n", "a  b\t\ta b\n")]
    [InlineData("-W", "a b\n", "ab\n", "a b\t\tab\n")]
    [InlineData("-E", "a\tb\n", "a       b\n", "a\tb\ta       b\n")]
    [InlineData("--strip-trailing-cr", "a\r\n", "a\n", "a\t\ta\n")]
    [InlineData("-B", "x\n\ny\n", "x\ny\n", "x\t\tx\n\t\ty\ny\t      (\n")]
    [InlineData("-B", "x\ny\n", "x\n\ny\n", "x\t\tx\ny\n\t      )\ty\n")]
    [InlineData("-Bs", "x\ny\n", "x\n\ny\n", "")]
    [InlineData("-I ^x -I ^y", "x\n", "y\n", "x\t\ty\n")]
    [InlineData("-I ^x -I ^y -l", "x\n", "y\n", "x\t      (\n")]
    [InlineData("-sl", "x\n", "x\n", "")]
    public async Task CommonRowsPreserveBothSpellings(string flags, string left, string right, string expected)
    {
        var tree = EndToEndHarness.BuildTree([("/a", left), ("/b", right)]);
        await using var result = await EndToEndHarness.RunScriptAsync($"sdiff -w30 {flags} /a /b", tree);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-i", "A\t\ta\nx\t      |\ty\nB\t\tb\n")]
    [InlineData("-i --left-column", "A\t      (\nx\t      |\ty\nB\t      (\n")]
    [InlineData("-si", "x\t      |\ty\n")]
    public async Task ComparisonRulesApplyToStreamingPrefixAndBufferedSuffix(string options, string expected)
    {
        var tree = EndToEndHarness.BuildTree([("/a", "A\nx\nB\n"), ("/b", "a\ny\nb\n")]);
        await using var result = await EndToEndHarness.RunScriptAsync($"sdiff -w30 {options} /a /b", tree);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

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
