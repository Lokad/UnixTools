namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class FindTestsEndToEnd
{
    [Theory]
    [InlineData("find / -type f -name --help", "/--help\n")]
    [InlineData("find / -type f -name=--help", "/--help\n")]
    [InlineData("find /input -printf --help", "--help")]
    [InlineData("find /input -exec echo --help {} \\;", "--help /input\n")]
    [InlineData("find /input -exec echo --help {} +", "--help /input\n")]
    [InlineData("find -- --help", "--help\n")]
    public async Task Find_HelpLookingValuesRemainData(string script, string expected)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script,
            EndToEndHarness.BuildTree([("/input", "data"), ("/--help", "data")]));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task Find_RedirectedHelpDoesNotDeleteInputs()
    {
        await using var result = await EndToEndHarness.RunScriptAsync("find /input -delete --help > /usage; cat /input",
            EndToEndHarness.BuildTree([("/input", "data")]));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("data", result.StdOut);
        Assert.Empty(result.StdErr);
        Assert.StartsWith("Usage: find ", await EndToEndHarness.ReadFileAsync(result.Host, "/usage"));
    }

    [Fact]
    public async Task Find_HelpRejectsAnInlineValue()
    {
        await using var result = await EndToEndHarness.RunScriptAsync("find --help=yes", EndToEndHarness.BuildTree([]));

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Equal("find: --help does not accept a value\n", result.StdErr);
    }

    [Fact]
    public async Task Find_ExecCommandInheritsLogicalDescriptors()
    {
        var tree = EndToEndHarness.BuildTree([("/input.txt", "input")]);
        const string script =
            "exec 9> /other; exec 3> /out; " +
            "find /input.txt -exec sh -c 'echo child >&3' \\;; " +
            "exec 3>&-; exec 9>&-; echo out:; cat /out; echo other:; cat /other";

        await using var result = await EndToEndHarness.RunScriptAsync(script, tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("out:\nchild\nother:\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Find_DefaultPrintsRootAndEntries()
    {
        var tree = EndToEndHarness.BuildTree(
            ["/docs"],
            [
                ("/docs/notes.txt", "notes"),
                ("/readme.md", "readme")
            ]);

        await using var result = await EndToEndHarness.RunScriptAsync("cd /; find", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(".\n./docs\n./docs/notes.txt\n./readme.md\n", result.StdOut);
    }

    [Fact]
    public async Task Find_NameMatchesQuotedGlobPattern()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/readme.md", "readme"),
            ("/readme.txt", "readme")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("cd /; find / -maxdepth 1 -name '*.md'", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("/readme.md\n", result.StdOut);
    }

    [Fact]
    public async Task Find_Printf_PipelineReportsLargestFile()
    {
        var tree = EndToEndHarness.BuildTree(
            [
                ("/small.txt", "a"),
                ("/big.txt", "abcdef")
            ]);

        var script = @"find / -type f -printf '%s %p\n' 2>/dev/null | sort -n | tail -1";
        await using var result = await EndToEndHarness.RunScriptAsync(script, tree);

        Assert.Equal("6 /big.txt\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
        Assert.Equal(0, result.ExitCode);
    }

    [Fact]
    public async Task Find_Printf_SortHeadReportsTopThreeLargestFiles()
    {
        var tree = EndToEndHarness.BuildTree(
            ["/docs", "/docs/reports"],
            [
                ("/docs/notes.txt", "hi"),
                ("/docs/reports/big.txt", "0123456789"),
                ("/docs/reports/medium.txt", "0123456"),
                ("/small.txt", "abc"),
                ("/docs/reports/tiny.txt", "x")
            ]);

        var script = @"find / -type f -printf '%s %p\n' | sort -nr | head -n 3";
        await using var result = await EndToEndHarness.RunScriptAsync(script, tree);

        Assert.Equal(
            "10 /docs/reports/big.txt\n7 /docs/reports/medium.txt\n3 /small.txt\n",
            result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
        Assert.Equal(0, result.ExitCode);
    }

    [Fact]
    public async Task Find_Printf_EmitsDepth()
    {
        var tree = EndToEndHarness.BuildTree(
            ["/docs"],
            [
                ("/docs/notes.txt", "notes"),
                ("/readme.md", "readme")
            ]);

        await using var result = await EndToEndHarness.RunScriptAsync("cd /; find / -printf '%d %p\\n'", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("0 /\n1 /docs\n2 /docs/notes.txt\n1 /readme.md\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Theory]
    [InlineData("/")]
    [InlineData("//")]
    [InlineData("///")]
    public async Task Find_RootBaseNameIsConsistentForPrintfAndName(string root)
    {
        var tree = EndToEndHarness.BuildTree([]);
        await using var result = await EndToEndHarness.RunScriptAsync(
            $"find {root} -maxdepth 0 -printf '<%f>\\n'; find {root} -maxdepth 0 -name / -print", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal($"</>\n{root}\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Find_PrintfT_UsesModifiedTime()
    {
        var tree = EndToEndHarness.BuildTree(
            Array.Empty<(string Path, DateTimeOffset ModifiedAt)>(),
            [
                ("/file.txt", "data", new DateTimeOffset(2024, 01, 02, 03, 04, 05, TimeSpan.Zero))
            ]);

        await using var result = await EndToEndHarness.RunScriptAsync("cd /; find / -maxdepth 1 -name file.txt -printf '%T+'", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("2024-01-02+03:04:05.0000000000", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Find_PrintfM_EmitsSymbolicPermissions()
    {
        var tree = TreeSource.Source(
            TreeSource.Directory("docs", FileTreePermission.ReadOnly),
            TreeSource.File("file.txt", "data", modifiedAt: null, blob: null, permission: FileTreePermission.ReadWrite));

        await using var result = await EndToEndHarness.RunScriptAsync("cd /; find / -maxdepth 1 -printf '%M %p\\n'", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("drwxrwxrwx /\ndr-xr-xr-x /docs\n-rwxrwxrwx /file.txt\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Find_Printfm_EmitsOctalPermissions()
    {
        var tree = TreeSource.Source(
            TreeSource.Directory("docs", FileTreePermission.ReadOnly),
            TreeSource.File("file.txt", "data", modifiedAt: null, blob: null, permission: FileTreePermission.ReadWrite));

        await using var result = await EndToEndHarness.RunScriptAsync("cd /; find / -maxdepth 1 -printf '%m %p\\n'", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("777 /\n555 /docs\n777 /file.txt\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Find_PrintfUnsupportedDirective_FailsCleanly()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "data")]);

        await using var result = await EndToEndHarness.RunScriptAsync("cd /; find / -maxdepth 1 -name file.txt -printf '%F'", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal("'%F' is not supported on this system.\n", result.StdErr);
    }

    [Fact]
    public async Task Find_INameMatchesQuotedGlobPattern()
    {
        var tree = EndToEndHarness.BuildTree([("/Readme.MD", "readme")]);

        await using var result = await EndToEndHarness.RunScriptAsync("cd /; find / -maxdepth 1 -iname \"*.md\"", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("/Readme.MD\n", result.StdOut);
    }

    [Fact]
    public async Task Find_GroupingWithParenthesesIsSupported()
    {
        var tree = EndToEndHarness.BuildTree(
            ["/docs"],
            [("/readme.md", "readme")]);

        await using var result = await EndToEndHarness.RunScriptAsync(
            "cd /; find / -mindepth 1 \\( -name readme.md -o -name docs \\)",
            tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("/docs\n/readme.md\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Find_LsPrintsStableUnixMetadata()
    {
        var tree = EndToEndHarness.BuildTree(
            Array.Empty<(string Path, DateTimeOffset ModifiedAt)>(),
            [
                ("/file.txt", "data", new DateTimeOffset(2024, 01, 02, 03, 04, 05, TimeSpan.Zero))
            ]);

        await using var result = await EndToEndHarness.RunScriptAsync(
            "find / -maxdepth 1 -name file.txt -ls",
            tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("0 1 -rwxrwxrwx 1 lokad lokad 4 Jan 02  2024 /file.txt\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Find_ExecRunsPerMatch()
    {
        var tree = EndToEndHarness.BuildTree(
            ["/first", "/second"],
            [
                ("/first/a.txt", "a"),
                ("/second/a.txt", "b")
            ]);

        await using var result = await EndToEndHarness.RunScriptAsync("cd /; find / -name a.txt -exec echo {} \\;", tree);

        Assert.Equal(0, result.ExitCode);
        var lines = result.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.Contains("/first/a.txt", lines);
        Assert.Contains("/second/a.txt", lines);
    }

    [Fact]
    public async Task Find_ExecPlusBatchesMatches()
    {
        var tree = EndToEndHarness.BuildTree(
            ["/first", "/second"],
            [
                ("/first/a.txt", "a"),
                ("/second/a.txt", "b")
            ]);

        await using var result = await EndToEndHarness.RunScriptAsync("cd /; find / -name a.txt -exec echo {} +", tree);

        Assert.Equal(0, result.ExitCode);
        var parts = result.StdOut.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, parts.Length);
        Assert.Contains("/first/a.txt", parts);
        Assert.Contains("/second/a.txt", parts);
    }

    [Fact]
    public async Task RoundedSizeSelectionFeedsNulDelimitedArguments()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/two blocks", new string('a', 1025)),
            ("/three blocks", new string('b', 2049))
        ]);
        await using var result = await EndToEndHarness.RunScriptAsync(
            "find / -type f -size 2k -print0 | xargs -0 printf '<%s>'", tree);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("</two blocks>", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task Find_QuotedGlobAndNegationFeedLiteralNamesToXargs()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/work/a file", "hi\n"),
            ("/work/x.old", "bad\n"),
            ("/work/sub/b", "bad\n")
        ]);
        await using var result = await EndToEndHarness.RunScriptAsync(
            "cd /work && find . -maxdepth 1 -type f ! -name \"*.old\" -print0 | xargs -0 cat", tree);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("hi\n"u8.ToArray(), result.Host.StandardOutput.Content.ToArray());
        Assert.Empty(result.Host.StandardError.Content.ToArray());
    }
}
