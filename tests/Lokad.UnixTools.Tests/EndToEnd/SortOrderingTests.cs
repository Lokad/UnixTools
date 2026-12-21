namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class SortOrderingTests
{
    [Theory]
    [InlineData("-V", "v2\nv1\nv1~rc\nv01\nv1.tar.gz\nv1.2\nv1a\nv1.02\nv1.2~rc\n",
        "v1~rc\nv01\nv1\nv1.tar.gz\nv1a\nv1.2~rc\nv1.02\nv1.2\nv2\n")]
    [InlineData("--version-sort -u", "v1\nv01\nv1~rc\nv0001\nv1.0\n", "v1~rc\nv1\nv1.0\n")]
    [InlineData("-V", "0\n.01\n~\n.a\n.a.0\n.b\n...\n..\n.\n\n.0~\n", "\n.\n..\n.0~\n.01\n.a\n.a.0\n.b\n...\n~\n0\n")]
    [InlineData("-Vfu", "v1\nV01\nv1a\nV1A\n", "v1\nv1a\n")]
    [InlineData("-Vdu", "ac\na-c\nv1~rc\nv1rc\nv1\n", "ac\nv1\nv1~rc\n")]
    [InlineData("-f", "a\nZ\n[\n_\n@\nb\n", "@\na\nb\nZ\n[\n_\n")]
    [InlineData("-n -k1,1V", "v10\nv2\nv1\n", "v1\nv2\nv10\n")]
    [InlineData("-k1,1n -k2,2V", "10 v1\n2 v10\n2 v1\n", "2 v1\n2 v10\n10 v1\n")]
    [InlineData("-nV -k1,1f", "c\nb\na\n", "a\nb\nc\n")]
    public async Task OrderingUsesEffectiveKeyModeAndSeparateWholeLineTieBreak(
        string options, string input, string expected)
    {
        var tree = EndToEndHarness.BuildTree([("/input", input)]);
        await using var result = await EndToEndHarness.RunScriptAsync($"sort {options} /input", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-nV")]
    [InlineData("-n -h")]
    [InlineData("-gh")]
    [InlineData("-Mi")]
    [InlineData("-dn")]
    [InlineData("-nV -k1,1")]
    [InlineData("-k1,1nV")]
    [InlineData("-k1n,1V")]
    [InlineData("-k1,1V -k2,2gh")]
    public async Task ConflictsOnAnyEffectiveKeyFailBeforeOpeningInputs(string options)
    {
        await using var result = await EndToEndHarness.RunScriptAsync($"sort {options} /missing", EndToEndHarness.BuildTree([]));

        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Contains("incompatible", result.StdErr);
    }

    [Theory]
    [InlineData("-s -k1,1", "x z\nx a\nb 2\n", "b 2\nx z\nx a\n")]
    [InlineData("--stable -sr -k1,1", "x z\nx a\nb 2\n", "x z\nx a\nb 2\n")]
    [InlineData("-sk1.2,1.3", "b02x\nz01w\na02a\n", "z01w\nb02x\na02a\n")]
    [InlineData("-sk1.3,1.3", "éa\nøz\näy\n", "éa\näy\nøz\n")]
    [InlineData("-st: -k1.3,1.3", "a:zy\nb:ax\nc:ay\n", "b:ax\nc:ay\na:zy\n")]
    [InlineData("-st: -k2.2b,2.2b", "a: 1Z\nb:1A\nc:1B\n", "b:1A\nc:1B\na: 1Z\n")]
    [InlineData("-st: -k2.2,2.2b", "a: 1Z\nb:1A\nc:1B\n", "a: 1Z\nb:1A\nc:1B\n")]
    [InlineData("-sb -k2.2,2.2", "a 1Z\nb  1A\nc 1B\n", "b  1A\nc 1B\na 1Z\n")]
    [InlineData("-sk1.2,1.0", "ba x3\nbb y2\naa x1\ncc y0\n", "ba x3\naa x1\nbb y2\ncc y0\n")]
    [InlineData("-sk2,1", "b z\na x\n", "b z\na x\n")]
    [InlineData("-sk2147483648,2147483649", "b z\na x\n", "b z\na x\n")]
    [InlineData("-st: -k3,3n -k1,1 -k2,2", "c:x:2\nb:y:2\na:x:3\nb:a:2\n", "b:a:2\nb:y:2\nc:x:2\na:x:3\n")]
    [InlineData("-sh", "-.01K\n0K\n.01M\n-10K\n.10k\n-0M\n-.0005\n",
        "-10K\n-.01K\n-.0005\n0K\n-0M\n.10k\n.01M\n")]
    public async Task StableFieldsUseBytePositionsAndIndependentBlankModifiers(
        string options, string input, string expected)
    {
        await using var result = await EndToEndHarness.RunScriptAsync($"sort {options}", EndToEndHarness.BuildTree([]),
            System.Text.Encoding.UTF8.GetBytes(input));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-k1.0")]
    [InlineData("-k1,")]
    [InlineData("-k1.1,1.")]
    [InlineData("-k1,0")]
    public async Task RejectsMalformedKeyPositions(string options)
    {
        await using var result = await EndToEndHarness.RunScriptAsync($"sort {options} /missing", EndToEndHarness.BuildTree([]));
        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Contains("invalid key", result.StdErr);
    }
}
