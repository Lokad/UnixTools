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
        var result = await EndToEndHarness.RunScriptAsync($"sort {options} /input", tree);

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
        var result = await EndToEndHarness.RunScriptAsync($"sort {options} /missing", EndToEndHarness.BuildTree([]));

        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Contains("incompatible", result.StdErr);
    }
}
