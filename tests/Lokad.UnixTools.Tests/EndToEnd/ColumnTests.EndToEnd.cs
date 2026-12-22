namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class ColumnTestsEndToEnd
{
    [Fact]
    public async Task Column_AlignsDelimitedUtf8Fields()
    {
        var tree = EndToEndHarness.BuildTree([("/table", "name,count\nx,12\nlong,3\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("column -t -s , /table", tree);

        Assert.Equal("name  count\nx     12\nlong  3\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
        Assert.Equal(0, result.ExitCode);
    }

    [Fact]
    public async Task Column_WithoutTableFlag_FillsColumns()
    {
        var tree = EndToEndHarness.BuildTree([("/items", "a\nb\nc\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("column /items", tree);

        Assert.Equal("a\tb\tc\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
        Assert.Equal(0, result.ExitCode);
    }

    [Theory]
    [InlineData("column -Sbad -S1", "column")]
    [InlineData("column -S-1", "column")]
    [InlineData("column --use-spaces=4294967296", "column")]
    [InlineData("column -S=1", "column")]
    [InlineData("column -cfoo -c80", "column")]
    [InlineData("column -c-1", "column")]
    [InlineData("column -tx", "column")]
    public async Task InvalidOperands_ReturnCommandDiagnostics(string script, string command)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([]));

        Assert.NotEqual(0, result.ExitCode);
        Assert.StartsWith(command + ":", result.StdErr);
    }

    [Theory]
    [InlineData("column -c11 -S1", "aaa:b\nx:y\na:ccc\ndd:ee\nabc:f\n", "aaa:b dd:ee\nx:y   abc:f\na:ccc\n")]
    [InlineData("column -c11 -S2", "aaaaa\nb\n", "aaaaa\nb\n")]
    [InlineData("column -c12 -S2 -S2", "aaaaa\nb\n", "aaaaa  b\n")]
    [InlineData("column -c11 -S1 -S2", "aaaaa\nb\n", "aaaaa\nb\n")]
    [InlineData("column -c11 -S2 --use-spaces=1", "aaaaa\nb\n", "aaaaa b\n")]
    [InlineData("column -c11 -S1 -S2 -S 1", "aaaaa\nb\n", "aaaaa b\n")]
    [InlineData("column -c8 -xS1", "界\na\nb\nc\nd\n", "界 a  b\nc  d\n")]
    [InlineData("column -c4 -S0", "a\nbb\n", "a bb\n")]
    [InlineData("column -c0 -S2", "a\nb\n", "a\nb\n")]
    [InlineData("column -S4294967295", "a\nb\n", "a\nb\n")]
    [InlineData("column -t -S4", "a b\n", "a  b\n")]
    [InlineData("column -s ''", "a\nb\n", "a\tb\n")]
    [InlineData("column -s:", "a\nb\n", "a\tb\n")]
    [InlineData("column -o,", "a\nb\n", "a\tb\n")]
    [InlineData("column -c8 -c16", "a\nb\nc\nd\ne\n", "a\td\nb\te\nc\n")]
    [InlineData("column -c16 -c8", "a\nb\nc\n", "a\nb\nc\n")]
    [InlineData("column --output-width=16 -xx", "a\nb\nc\nd\ne\n", "a\tb\nc\td\ne\n")]
    [InlineData("column -c32 --fillrows", "12345678\nb\nc\nd\n", "12345678\tb\nc\t\td\n")]
    [InlineData("column -t -s ''", "a b\nc d\n", "a b\nc d\n")]
    [InlineData("column -t", "a\n\n \t \n\rb\nb\n", "a\n\rb\nb\n")]
    [InlineData("column -tL --keep-empty-lines", "\na\n\n \t \nb\n", "\na\n\n\nb\n")]
    [InlineData("column -ts,", "a,b\n\n \t\nc,d\n", "a  b\nc  d\n")]
    [InlineData("column -t -s , -o ' | '", "a,,c\nlong,b,\n", "a    |   | c\nlong | b | \n")]
    [InlineData("column -t", "\t a   b\nlong\tc\n", "a     b\nlong  c\n")]
    public async Task Column_PreservesFieldAndSeparatorRules(string script, string input, string expected)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            script, EndToEndHarness.BuildTree([]), System.Text.Encoding.UTF8.GetBytes(input));

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal(expected, result.StdOut);
    }

    [Theory]
    [InlineData("a\r,b\nlong,c\r", "a\r     b\nlong  c\r\n")]
    [InlineData("界,x\na,y\n", "界  x\na   y\n")]
    [InlineData("e\u0301,x\nz,y\n", "e\u0301  x\nz  y\n")]
    public async Task Column_UsesDisplayWidthsAndRetainsCrData(string input, string expected)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "column -t -s ,", EndToEndHarness.BuildTree([]), System.Text.Encoding.UTF8.GetBytes(input));

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal(expected, result.StdOut);
    }
}
