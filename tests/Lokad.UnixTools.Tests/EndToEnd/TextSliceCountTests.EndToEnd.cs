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
    [InlineData("tail -n+3 -n2", "1\n2\n3\n4\n5\n6\n7\n8\n9\na\nb\nc")]
    [InlineData("tail -c+2 --lines=1", "0\n1\n2\n3\n4\n5\n6\n7\n8\n9\na\nb\nc")]
    [InlineData("tail -n+2 -c-23", "b\nc")]
    [InlineData("tail -n1 --bytes 3", "b\nc")]
    [InlineData("tail -3c", "b\nc")]
    [InlineData("tail -n9223372036854775808", "0\n1\n2\n3\n4\n5\n6\n7\n8\n9\na\nb\nc")]
    [InlineData("tail -c-9223372036854775808", "0\n1\n2\n3\n4\n5\n6\n7\n8\n9\na\nb\nc")]
    [InlineData("head -c9223372036854775808", "0\n1\n2\n3\n4\n5\n6\n7\n8\n9\na\nb\nc")]
    [InlineData("head -c -1", "0\n1\n2\n3\n4\n5\n6\n7\n8\n9\na\nb\n")]
    [InlineData("head --lines=-2", "0\n1\n2\n3\n4\n5\n6\n7\n8\n9\na\n")]
    [InlineData("head -n-0", "0\n1\n2\n3\n4\n5\n6\n7\n8\n9\na\nb\nc")]
    [InlineData("head -n-1 --bytes=3", "0\n1")]
    [InlineData("head -1 -n2", "0\n1\n")]
    [InlineData("head -3c", "0\n1")]
    [InlineData("head -c-1K", "")]
    [InlineData("head -n -100", "")]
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
            await using var result = await EndToEndHarness.RunScriptAsync(script, tree);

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
    [InlineData("head", "-n1g", "invalid count")]
    [InlineData("tail", "-c1KBx", "invalid count")]
    [InlineData("head", "-1 -2", "invalid option -- -2")]
    [InlineData("tail", "-1 -2", "invalid option -- -1")]
    [InlineData("tail", "-c3 -12", "invalid option -- -1")]
    [InlineData("tail", "-1 a b", "invalid option -- -1")]
    [InlineData("tail", "-n +3 -12", "invalid option -- -1")]
    [InlineData("tail", "-12 -c3", "invalid option -- -1")]
    [InlineData("head", "--quiet=1", "invalid option -- --quiet")]
    [InlineData("tail", "--zero-terminated=", "invalid option -- --zero-terminated")]
    public async Task InvalidCountsHaveDistinctDiagnostics(string tool, string arguments, string diagnostic)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            tool + " " + arguments, EndToEndHarness.BuildTree([]));

        Assert.Equal(1, result.ExitCode);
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
        await using var result = await EndToEndHarness.RunScriptAsync(command, EndToEndHarness.BuildTree([]));

        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Equal("shell: text argument must be valid UTF-8\n", result.StdErr);
    }

    [Theory]
    [InlineData("tail -n1 - ./- -", "==> standard input <==\nb\n==> ./- <==\nd\n\n==> standard input <==\n")]
    [InlineData("tail -vvq -n1 - ./-", "bd\n")]
    [InlineData("tail -q --verbose --lines=1", "==> standard input <==\nb")]
    [InlineData("head --silent -v --quiet -n1 - ./-", "a\nc\n")]
    [InlineData("head -qv -n1", "==> standard input <==\na\n")]
    [InlineData("head -n-1 /empty", "")]
    [InlineData("head -c-1 /empty", "")]
    [InlineData("head -n-1 - ./-", "==> standard input <==\na\n\n==> ./- <==\nc\n")]
    public async Task HeaderModesAndBorrowedStdinFollowOperandOrder(string command, string expected)
    {
        var tree = EndToEndHarness.BuildTree([("/-", "c\nd\n"), ("/empty", "")]);
        await using var result = await EndToEndHarness.RunScriptAsync("printf 'a\\nb' | " + command, tree);
        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal(expected, result.StdOut);
    }
}
