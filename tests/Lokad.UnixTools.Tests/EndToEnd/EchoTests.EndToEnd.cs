namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class EchoTestsEndToEnd
{
    [Fact]
    public async Task RegisteredEchoConsumesRepeatedOptionGroupsAndStopsAtBackslashC()
    {
        // A bare echo in this fixture is a builtin owned by the Bash dependency.
        await using var result = await EndToEndHarness.RunScriptAsync(
            "/usr/bin/echo -neE -e 'one\\ttwo\\c' three", EndToEndHarness.BuildTree([]));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("one\ttwo", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("echo hello 1</dev/null", 1)]
    [InlineData("/usr/bin/echo hello 1</dev/null", 1)]
    [InlineData("echo hello >/dev/null", 0)]
    [InlineData("/usr/bin/echo hello >/dev/null", 0)]
    [InlineData("echo hello 1<>/dev/null", 0)]
    [InlineData("/usr/bin/echo hello 1<>/dev/null", 0)]
    public async Task Echo_RespectsNullDeviceAccess(string script, int expectedExitCode)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([]));

        Assert.Equal(expectedExitCode, result.ExitCode);
        Assert.Empty(result.StdOut);
    }

    [Fact]
    public async Task Echo_PrintsArgumentsWithNewline()
    {
        var tree = EndToEndHarness.BuildTree([]);

        await using var result = await EndToEndHarness.RunScriptAsync("echo hello world", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("hello world\n", result.StdOut);
    }

    [Fact]
    public async Task Echo_PrintsEmptyLineWhenNoArguments()
    {
        var tree = EndToEndHarness.BuildTree([]);

        await using var result = await EndToEndHarness.RunScriptAsync("echo", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("\n", result.StdOut);
    }

    [Fact]
    public async Task Echo_UsesStdOutOverride()
    {
        var tree = EndToEndHarness.BuildTree([]);

        await using var result = await EndToEndHarness.RunScriptAsync("echo hi > /out.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal("hi\n", await EndToEndHarness.ReadFileAsync(result.Host, "/out.txt"));
    }

    [Fact]
    public async Task Echo_LeadingDashN_SuppressesTrailingNewline()
    {
        var tree = EndToEndHarness.BuildTree([]);

        await using var result = await EndToEndHarness.RunScriptAsync("echo -n HELLO_WORLD > /out.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal("HELLO_WORLD", await EndToEndHarness.ReadFileAsync(result.Host, "/out.txt"));
    }

    [Fact]
    public async Task Echo_SingleQuotedGlobIsLiteral()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/a.txt", "a"),
            ("/b.txt", "b")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("cd /; echo '*.txt'", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("*.txt\n", result.StdOut);
    }

    [Fact]
    public async Task Echo_DoubleQuotedGlobIsLiteral()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/a.txt", "a"),
            ("/b.txt", "b")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("cd /; echo \"*.txt\"", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("*.txt\n", result.StdOut);
    }

    [Fact]
    public async Task Echo_UnquotedGlobExpands()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/a.txt", "a"),
            ("/b.txt", "b"),
            ("/note.md", "n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("cd /; echo *.txt", tree);

        Assert.Equal(0, result.ExitCode);
        var parts = result.StdOut.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, parts.Length);
        Assert.Contains("a.txt", parts);
        Assert.Contains("b.txt", parts);
    }

    [Fact]
    public async Task Echo_GlobRespectsQuotedBracketSegment()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/ax[bc]", "x"),
            ("/axb", "b"),
            ("/axc", "c")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("cd /; echo a*'[bc]'", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("ax[bc]\n", result.StdOut);
    }
}
