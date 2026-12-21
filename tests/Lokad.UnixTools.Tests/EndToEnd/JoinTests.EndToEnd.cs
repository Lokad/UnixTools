namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class JoinTestsEndToEnd
{
    [Theory]
    [InlineData("-t, -t, --header --header -j1 -11 -2 1 -o 0,1.2,2.2", "id,L,R\na,A,n\nb,,\n")]
    [InlineData("-t, --header -o 0 -o 0 -a2 -a1 -a2", "id,id\na,a\nb,b\nc,c\nx,x\n")]
    [InlineData("-t, --header -v1", "id,L,S,R\nx,X\n")]
    [InlineData("-t, --header -v1 -v2 -v1 -e X -o auto", "id,L,S,R\nc,X,X,C\nx,X,X,X\n")]
    [InlineData("-t, --header -a2 -v1 -e X -o auto", "id,L,S,R\nc,X,X,C\nx,X,X,X\n")]
    [InlineData("-t, --header -a2 -a1 -o auto -e X -eX", "id,L,S,R\na,A,X,n\nb,X,xx,X\nc,X,X,C\nx,X,X,X\n")]
    [InlineData("-t, --header -a2 -a1 -o auto -o 0", "id\na\nb\nc\nx\n")]
    [InlineData("-t, --header -e X -o '0 1.2 2.2'", "id,L,R\na,A,n\nb,X,X\n")]
    public async Task HeadersProjectionsAndUnpairedRows(string options, string expected)
    {
        var tree = EndToEndHarness.BuildTree([
            ("/l", "id,L,S\na,A\nb,,xx,yy\nx,X\n"),
            ("/r", "ID,R\na,n,plus\nb,\nc,C\n")
        ]);
        var result = await EndToEndHarness.RunScriptAsync($"join {options} l r", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-1 2 -1 1")]
    [InlineData("-22 -21")]
    [InlineData("-j 2 -11")]
    [InlineData("-21 -j 2")]
    [InlineData("-j0 -j1")]
    [InlineData("-t, -t:")]
    [InlineData("-e X -e Y")]
    [InlineData("-v3")]
    [InlineData("-o 0,,1.1")]
    public async Task InvalidOptionOccurrencesPrecedeInputErrors(string options)
    {
        var result = await EndToEndHarness.RunScriptAsync($"join {options} missing other", EndToEndHarness.BuildTree([]));

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.StartsWith("join: ", result.StdErr);
        Assert.DoesNotContain("missing", result.StdErr);
    }

    [Fact]
    public async Task NulModeUsesTheSelectedFieldAndRetainsLf()
    {
        var tree = EndToEndHarness.BuildTree([("/l", "first\nline,a\0next,b"), ("/r", "right,a\0other,c")]);
        var result = await EndToEndHarness.RunScriptAsync("join -zz --zero-terminated -t, -j2 l r", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("a,first\nline,right\0", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task ExplicitEmptySeparatorUsesTheWholeRecord()
    {
        var tree = EndToEndHarness.BuildTree([("/l", "a x\nb y\n"), ("/r", "a z\nb y\n")]);
        var result = await EndToEndHarness.RunScriptAsync("join -t '' l r", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("b y\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task OnlyUnpairedSkipsEntireDuplicateGroupsOnBothSides()
    {
        var tree = EndToEndHarness.BuildTree([("/l", "a x\na y\nb z\n"), ("/r", "a 1\na 2\na 3\nc 4\n")]);
        var result = await EndToEndHarness.RunScriptAsync("join -v1 -v2 l r", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("b z\nc 4\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }
}
