namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class TextSliceCountTestsEndToEnd
{
    [Theory]
    [InlineData("tail -12", "1\n2\n3\n4\n5\n6\n7\n8\n9\na\nb\nc")]
    [InlineData("tail -10", "3\n4\n5\n6\n7\n8\n9\na\nb\nc")]
    [InlineData("tail -100", "0\n1\n2\n3\n4\n5\n6\n7\n8\n9\na\nb\nc")]
    [InlineData("tail -n12", "1\n2\n3\n4\n5\n6\n7\n8\n9\na\nb\nc")]
    [InlineData("tail -n-12", "1\n2\n3\n4\n5\n6\n7\n8\n9\na\nb\nc")]
    [InlineData("tail -n+12", "b\nc")]
    [InlineData("tail -c3", "b\nc")]
    [InlineData("tail -c-3", "b\nc")]
    [InlineData("tail -c+23", "b\nc")]
    [InlineData("tail -0", "")]
    [InlineData("tail -n0", "")]
    [InlineData("tail -c0", "")]
    [InlineData("tail -n+0", "0\n1\n2\n3\n4\n5\n6\n7\n8\n9\na\nb\nc")]
    [InlineData("tail -2147483647", "0\n1\n2\n3\n4\n5\n6\n7\n8\n9\na\nb\nc")]
    [InlineData("tail -c2147483647", "0\n1\n2\n3\n4\n5\n6\n7\n8\n9\na\nb\nc")]
    [InlineData("tail -2147483648", "0\n1\n2\n3\n4\n5\n6\n7\n8\n9\na\nb\nc")]
    [InlineData("tail -c-2147483648", "0\n1\n2\n3\n4\n5\n6\n7\n8\n9\na\nb\nc")]
    [InlineData("tail -n+2147483648", "")]
    [InlineData("tail -c +3849687652", "")]
    [InlineData("tail -c9223372036854775807", "0\n1\n2\n3\n4\n5\n6\n7\n8\n9\na\nb\nc")]
    [InlineData("tail -n-9223372036854775807", "0\n1\n2\n3\n4\n5\n6\n7\n8\n9\na\nb\nc")]
    [InlineData("tail -c+9223372036854775807", "")]
    [InlineData("tail -n+9223372036854775807", "")]
    [InlineData("tail -n +3 -12", "1\n2\n3\n4\n5\n6\n7\n8\n9\na\nb\nc")]
    [InlineData("tail -c +2 -1", "c")]
    [InlineData("tail -12 -c3", "b\nc")]
    [InlineData("tail -c3 -12", "1\n2\n3\n4\n5\n6\n7\n8\n9\na\nb\nc")]
    [InlineData("head -12", "0\n1\n2\n3\n4\n5\n6\n7\n8\n9\na\nb\n")]
    [InlineData("head -n+2", "0\n1\n")]
    [InlineData("head -c3", "0\n1")]
    [InlineData("head -2147483648", "0\n1\n2\n3\n4\n5\n6\n7\n8\n9\na\nb\nc")]
    [InlineData("head -c 5896626051", "0\n1\n2\n3\n4\n5\n6\n7\n8\n9\na\nb\nc")]
    [InlineData("head -n9223372036854775807", "0\n1\n2\n3\n4\n5\n6\n7\n8\n9\na\nb\nc")]
    [InlineData("head -c9223372036854775807", "0\n1\n2\n3\n4\n5\n6\n7\n8\n9\na\nb\nc")]
    public async Task CountsWorkForFilesAndPipelines(string command, string expected)
    {
        var tree = EndToEndHarness.BuildTree([("/input", "0\n1\n2\n3\n4\n5\n6\n7\n8\n9\na\nb\nc")]);

        foreach (var script in new[] { command + " /input", "cat /input | " + command })
        {
            var result = await EndToEndHarness.RunScriptAsync(script, tree);

            Assert.Equal(0, result.ExitCode);
            Assert.Empty(result.StdErr);
            Assert.Equal(expected, result.StdOut);
        }
    }

    [Theory]
    [InlineData("tail", "-n", "missing option value")]
    [InlineData("tail", "-c", "missing option value")]
    [InlineData("head", "-c", "missing option value")]
    [InlineData("tail", "-n ''", "invalid count")]
    [InlineData("tail", "-12x", "invalid count")]
    [InlineData("tail", "-c+", "invalid count")]
    [InlineData("tail", "-n12x", "invalid count")]
    [InlineData("head", "-12x", "invalid count")]
    [InlineData("head", "-n-2", "invalid count")]
    [InlineData("tail", "-n9223372036854775808", "invalid count")]
    [InlineData("tail", "-c-9223372036854775808", "invalid count")]
    [InlineData("head", "-c9223372036854775808", "invalid count")]
    public async Task InvalidCountsHaveDistinctDiagnostics(string tool, string arguments, string diagnostic)
    {
        var result = await EndToEndHarness.RunScriptAsync(
            tool + " " + arguments, EndToEndHarness.BuildTree([]));

        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Equal(tool + ": " + diagnostic + "\n", result.StdErr);
    }

    [Theory]
    [InlineData("tail -1$'\\377'")]
    [InlineData("tail -n$'\\377'")]
    [InlineData("tail -c $'\\377'")]
    [InlineData("head -1$'\\377'")]
    [InlineData("head -n$'\\377'")]
    public async Task CountsRequireUtf8(string command)
    {
        var result = await EndToEndHarness.RunScriptAsync(command, EndToEndHarness.BuildTree([]));

        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Equal("shell: text argument must be valid UTF-8\n", result.StdErr);
    }
}
