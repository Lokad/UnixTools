namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class SortMergeTests
{
    [Theory]
    [InlineData("-m -k1,1 /a /b", "1 k\n1 z\n1 a\n2 a\n3 z\n4 k\n")]
    [InlineData("-ms -k1,1 /a /b", "1 z\n1 a\n1 k\n2 a\n3 z\n4 k\n")]
    [InlineData("-mu -k1,1 /a /b", "1 z\n2 a\n3 z\n4 k\n")]
    [InlineData("-mu -k1,1 /a /b -o /b && cat /b", "1 z\n2 a\n3 z\n4 k\n")]
    [InlineData("-ms -k1,1 --files0-from=/names", "1 z\n1 a\n1 k\n2 a\n3 z\n4 k\n")]
    [InlineData("--merge -m /a", "1 z\n1 a\n3 z\n")]
    public async Task CombinesOnlyTheCurrentHeadsAndUsesInputOrderForStableKeys(string arguments, string expected)
    {
        var tree = EndToEndHarness.BuildTree([
            ("/a", "1 z\n1 a\n3 z\n"), ("/b", "1 k\n2 a\n4 k\n"), ("/names", "a\0b\0")
        ]);
        await using var result = await EndToEndHarness.RunScriptAsync($"sort {arguments}", tree);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task NumericMergeWithStdinPreservesNulRecordsAndCompletesTheFinalRecord()
    {
        var tree = EndToEndHarness.BuildTree([("/a", "2\0" + "10\0")]);
        await using var result = await EndToEndHarness.RunScriptAsync("sort -mnz - /a -", tree, "1\03"u8.ToArray());
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("1\0" + "2\0" + "3\0" + "10\0", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task MergeWithOrderCheckChecksTheSingleInput()
    {
        var tree = EndToEndHarness.BuildTree([("/a", "b\na\n")]);
        await using var result = await EndToEndHarness.RunScriptAsync("sort -cm /a", tree);
        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Equal("sort: /a:2: disorder: a\n", result.StdErr);
    }
}
