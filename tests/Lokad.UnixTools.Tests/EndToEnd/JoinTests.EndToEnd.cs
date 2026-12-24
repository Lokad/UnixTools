namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class JoinTestsEndToEnd
{
    [Theory]
    [InlineData("", "b\na\n", "c\n", "", "")]
    [InlineData("-a1 -a2", "b\na\n", "c\n", "b\na\nc\n", "")]
    [InlineData("-a1 -a2", "c\n", "b\na\n", "b\na\nc\n", "")]
    [InlineData("--check-order", "b\na\n", "c\n", "", "join: l:2: is not sorted: a\n")]
    [InlineData("", "c\nb\na\n", "d\n", "", "join: l:3: is not sorted: a\njoin: input is not in sorted order\n")]
    [InlineData("--nocheck-order", "c\nb\na\n", "d\n", "", "")]
    public async Task OrderCheckingStartsAfterTheFirstUnpairedRead(
        string flags, string left, string right, string output, string error)
    {
        var tree = EndToEndHarness.BuildTree([("/l", left), ("/r", right)]);
        await using var result = await EndToEndHarness.RunScriptAsync($"join {flags} l r", tree);
        Assert.Equal(error.Length == 0 ? 0 : 1, result.ExitCode);
        Assert.Equal(output, result.StdOut);
        Assert.Equal(error, result.StdErr);
    }

    [Theory]
    [InlineData("", "a 1\na 2\nb 3\nb 4\n", "  a x y \nb\tz  w\n", "a 1 x y\na 2 x y\nb 3 z w\nb 4 z w\n")]
    [InlineData("-t,", "a,1\na,2\nb,3\nb,4\n", "a,,x,\nb\n", "a,1,,x,\na,2,,x,\nb,3\nb,4\n")]
    [InlineData("-t, -e X", "a,1\na,2", "a,,x,", "a,1,X,x,X\na,2,X,x,X\n")]
    [InlineData("-z", "a 1\0a 2\0", "a x\ny\0", "a 1 x y\0a 2 x y\0")]
    public async Task RepeatedMatchesUseEachOwnersFormattedFields(
        string options, string left, string right, string expected)
    {
        var tree = EndToEndHarness.BuildTree([("/l", left), ("/r", right)]);
        await using var result = await EndToEndHarness.RunScriptAsync($"join {options} l r", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("bad good", "KEY,H,H\na,a,z\nc,b,z\n", true)]
    [InlineData("--check-order bad good", "KEY,H,H\na,a,z\n", false)]
    [InlineData("--nocheck-order --check-order good bad", "KEY,H,H\na,z,a\n", false)]
    public async Task OrderDiagnosticsUseSelectedKeyAndPhysicalLineNumber(string arguments, string expected, bool summary)
    {
        var tree = EndToEndHarness.BuildTree([
            ("/bad", "H,KEY\na,a\nb,c\nc,b\n"),
            ("/good", "H,KEY\nz,a\nz,b\nz,c\n")
        ]);
        await using var result = await EndToEndHarness.RunScriptAsync($"join -t, --header -j2 {arguments}", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Equal("join: bad:4: is not sorted: c,b\n"
            + (summary ? "join: input is not in sorted order\n" : ""), result.StdErr);
    }

    [Theory]
    [InlineData("bad bad", "b,0,0\nb,0,1\nb,1,0\nb,1,1\na,2,2\n", "")]
    [InlineData("--check-order --nocheck-order bad good", "b,0,0\nb,1,0\n", "")]
    [InlineData("--check-order bad good", "", "join: bad:3: is not sorted: a,2\n")]
    [InlineData("--check-order good bad", "", "join: bad:3: is not sorted: a,2\n")]
    public async Task OnlyStrictModeChecksBothCompleteGroupsBeforeEmittingPairs(string arguments, string expected, string diagnostic)
    {
        var tree = EndToEndHarness.BuildTree([("/bad", "b,0\nb,1\na,2\n"), ("/good", "b,0\nc,2\n")]);
        await using var result = await EndToEndHarness.RunScriptAsync($"join -t, {arguments}", tree);

        Assert.Equal(diagnostic == "" ? 0 : 1, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Equal(diagnostic, result.StdErr);
    }

    [Theory]
    [InlineData("-ii", "A,L1,R1\nA,L1,R2\na,L2,R1\na,L2,R2\nB,L3,R3\n")]
    [InlineData("--ignore-case --check-order", "A,L1,R1\nA,L1,R2\na,L2,R1\na,L2,R2\nB,L3,R3\n")]
    [InlineData("--ignore-case -v1 -v2", "")]
    public async Task CaseFoldingIsSharedByMatchingGroupingAndOrderChecks(string options, string expected)
    {
        var tree = EndToEndHarness.BuildTree([("/l", "A,L1\na,L2\nB,L3\n"), ("/r", "a,R1\nA,R2\nb,R3\n")]);
        await using var result = await EndToEndHarness.RunScriptAsync($"join -t, {options} l r", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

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
        await using var result = await EndToEndHarness.RunScriptAsync($"join {options} l r", tree);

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
        await using var result = await EndToEndHarness.RunScriptAsync($"join {options} missing other", EndToEndHarness.BuildTree([]));

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.StartsWith("join: ", result.StdErr);
        Assert.DoesNotContain("missing", result.StdErr);
    }

    [Theory]
    [InlineData("\n", "a b c\0")]
    [InlineData("\n\t ", "a b c\0")]
    [InlineData("\r", "")]
    [InlineData("\v", "")]
    [InlineData("\f", "")]
    public async Task DefaultNulFieldsUseOnlySpaceTabAndLf(string blank, string output)
    {
        var tree = EndToEndHarness.BuildTree([("/l", $"a{blank}b\0"), ("/r", $"a{blank}c\0")]);
        await using var result = await EndToEndHarness.RunScriptAsync("join -z l r", tree);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(output, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task NulModeUsesTheSelectedFieldAndRetainsLf()
    {
        var tree = EndToEndHarness.BuildTree([("/l", "first\nline,a\0next,b"), ("/r", "right,a\0other,c")]);
        await using var result = await EndToEndHarness.RunScriptAsync("join -zz --zero-terminated -t, -j2 l r", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("a,first\nline,right\0", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task ExplicitEmptySeparatorUsesTheWholeRecord()
    {
        var tree = EndToEndHarness.BuildTree([("/l", "a x\nb y\n"), ("/r", "a z\nb y\n")]);
        await using var result = await EndToEndHarness.RunScriptAsync("join -t '' l r", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("b y\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task OnlyUnpairedSkipsEntireDuplicateGroupsOnBothSides()
    {
        var tree = EndToEndHarness.BuildTree([("/l", "a x\na y\nb z\n"), ("/r", "a 1\na 2\na 3\nc 4\n")]);
        await using var result = await EndToEndHarness.RunScriptAsync("join -v1 -v2 l r", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("b z\nc 4\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }
}
