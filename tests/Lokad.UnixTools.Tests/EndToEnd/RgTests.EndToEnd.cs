using System.Text.Json;
using System.Threading.Tasks;

namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class RgTestsEndToEnd
{
    [Theory]
    [InlineData("rg x 0>/dev/null")]
    [InlineData("rg --encoding=none x 0>/dev/null")]
    public async Task Rg_UnreadableStandardInputIsAnError(string script)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([]));

        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Equal("rg: <stdin>: Bad file descriptor\n", result.StdErr);
    }

    [Theory]
    [InlineData("seq 9223372036854775807 | rg -M1 . | head -n1", "[Omitted long matching line]\n")]
    [InlineData("printf 'hit\\nlater\\n' | (rg -M3 -m1 hit; cat)", "[Omitted long matching line]\nlater\n")]
    public async Task Rg_ColumnLimitsPreservePipeProgressAndBorrowedInput(string script, string expected)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([]));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("printf 'café\\r\\n' | iconv -tUTF-16 | rg -n café", "1:café\r\n")]
    [InlineData("printf 'café\\r\\n' | iconv -tUTF-16BE | rg -Eutf-16be -n café", "1:café\r\n")]
    [InlineData("seq 9223372036854775807 | iconv -tUTF-16 | rg . | head -n1", "1\n")]
    [InlineData("printf '\\xEF\\xBB\\xBFhit\\nlater\\n' | (rg -m1 hit; cat)", "hit\nlater\n")]
    public async Task Rg_DecodesPipesAndPreservesEarlyClosure(string script, string expected)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([]));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("rg -H hit /a", "/a:hit\n")]
    [InlineData("rg --with-filename hit /a /b", "/a:hit\n/b:hit\n")]
    [InlineData("rg -HI hit /a /b", "hit\nhit\n")]
    [InlineData("rg -IHI hit /a", "hit\n")]
    [InlineData("rg -I --with-filename -c hit /a", "/a:1\n")]
    [InlineData("rg --with-filename --no-filename hit /a", "hit\n")]
    [InlineData("rg -H -e -I /a", "/a:-I\n")]
    [InlineData("printf 'hit\\n' | rg -IHn hit", "<stdin>:1:hit\n")]
    [InlineData("printf 'hit\\n' | rg --with-filename -c hit -", "<stdin>:1\n")]
    public async Task Rg_LastFilenameOptionControlsPrefixes(string script, string expected)
    {
        var tree = EndToEndHarness.BuildTree([("/a", "hit\n-I\n"), ("/b", "hit\n")]);
        await using var result = await EndToEndHarness.RunScriptAsync(script, tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-I")]
    [InlineData("--no-filename")]
    public async Task Rg_NoFilenameSuppressesPathPrefixes(string option)
    {
        var tree = EndToEndHarness.BuildTree([
            ("/a.txt", "needle\n"),
            ("/b.txt", "needle\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync($"rg -n {option} needle /a.txt /b.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("1:needle\n1:needle\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("rg --no-filename -o 'https://[^ ]+' /a /b | sort > /links; cat /links",
        "https://example.com/a\nhttps://example.com/b\n")]
    [InlineData("rg --no-filename '^write ' /script > /extracted; cat /extracted", "write Items as Items\n")]
    [InlineData("printf 'hit\\n' | rg -nIo hit - /b", "1:hit\n1:hit\n")]
    [InlineData("printf 'hit\\n' | rg --no-filename -c hit - /b", "1\n1\n")]
    public async Task Rg_NoFilenameWorksInPipelines(string script, string expected)
    {
        var tree = EndToEndHarness.BuildTree([
            ("/a", "link https://example.com/b\n"),
            ("/b", "hit https://example.com/a\n"),
            ("/script", "show Items\nwrite Items as Items\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync(script, tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("--files", "/file\n")]
    [InlineData("-l needle", "/file\n")]
    [InlineData("-cl needle", "/file\n")]
    [InlineData("-Ul needle", "/file\n")]
    [InlineData("--json needle", "{\"type\":\"match\",\"path\":\"/file\",\"line_number\":1,\"line\":\"needle\\n\"}\n")]
    [InlineData("--json -U needle", "{\"type\":\"match\",\"path\":\"/file\",\"line_number\":1,\"line\":\"needle\\n\"}\n")]
    [InlineData("--json --files", "{\"type\":\"file\",\"path\":\"/file\"}\n")]
    [InlineData("--json -l needle", "{\"type\":\"file\",\"path\":\"/file\"}\n")]
    public async Task Rg_NoFilenamePreservesListingAndJsonPaths(string options, string expected)
    {
        var tree = EndToEndHarness.BuildTree([("/file", "needle\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync($"rg -I {options} /file", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task Rg_NoFilenamePreservesDiagnosticPaths()
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "rg --no-filename needle /missing", EndToEndHarness.BuildTree([]));

        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Equal("rg: /missing: No such file or directory\n", result.StdErr);
    }

    [Theory]
    [InlineData("printf 'miss\\nhit\\n' | rg hit", "hit\n", 0)]
    [InlineData("rg hit < /input", "hit\n", 0)]
    [InlineData("rg hit <<<'hit'", "hit\n", 0)]
    [InlineData("printf '' | rg hit", "", 1)]
    [InlineData("rg hit < /empty", "", 1)]
    [InlineData("printf 'miss\\n' | rg hit", "", 1)]
    [InlineData("printf 'hit\\n' | rg hit /file", "/file:hit from file\n", 0)]
    [InlineData("printf 'hit\\n' | rg hit -", "hit\n", 0)]
    [InlineData("printf 'hit\\n' | rg hit - /file", "<stdin>:hit\n/file:hit from file\n", 0)]
    [InlineData("printf 'hit\\n' | rg hit /file -", "/file:hit from file\n<stdin>:hit\n", 0)]
    [InlineData("printf 'hit\\n' | rg hit /file - /file", "/file:hit from file\n<stdin>:hit\n/file:hit from file\n", 0)]
    [InlineData("seq 9223372036854775807 | rg -q hit /file -", "", 0)]
    [InlineData("printf 'hit\\n' | rg hit ./-", "./-:hit from file\n", 0)]
    [InlineData("printf 'miss\\nhit\\n' | rg -n hit", "2:hit\n", 0)]
    [InlineData("printf 'hit hit\\n' | rg -o hit", "hit\nhit\n", 0)]
    [InlineData("printf 'hit\\n' | rg -l hit", "<stdin>\n", 0)]
    [InlineData("printf 'hit\\n' | rg -q hit", "", 0)]
    [InlineData("printf 'before\\nhit\\nafter\\nlast\\n' | rg -C 1 -m 1 hit", "before\nhit\nafter\n", 0)]
    public async Task Rg_SelectsStandardInputOrExplicitPaths(string script, string output, int exitCode)
    {
        var tree = EndToEndHarness.BuildTree([
            ("/input", "miss\nhit\n"),
            ("/empty", ""),
            ("/-", "hit from file\n"),
            ("/file", "hit from file\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync(script, tree);

        Assert.Equal(exitCode, result.ExitCode);
        Assert.Equal(output, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task Rg_WithoutInputSearchesCurrentDirectory()
    {
        var tree = EndToEndHarness.BuildTree([("/file", "hit\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("rg hit", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("./file:hit\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task Rg_JsonIdentifiesStandardInput()
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "printf 'hit\\n' | rg --json hit", EndToEndHarness.BuildTree([]));

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        using var json = JsonDocument.Parse(result.StdOut);
        Assert.Equal("<stdin>", json.RootElement.GetProperty("path").GetString());
        Assert.Equal("hit\n", json.RootElement.GetProperty("line").GetString());
    }

    [Theory]
    [InlineData("rg hit", "hit\n")]
    [InlineData("rg --files", "./file\n")]
    public async Task Rg_UsesHostInputForSearchButNotFileListing(string script, string output)
    {
        var tree = EndToEndHarness.BuildTree([("/file", "unrelated\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync(script, tree, "hit\n"u8.ToArray());

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(output, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("seq 9223372036854775807 | rg . | head -n 1", "1\n")]
    [InlineData("seq 9223372036854775807 | rg -C 1 . | head -n 1", "1\n")]
    [InlineData("printf 'hit\\nlater\\n' | (rg -m 1 hit; cat)", "hit\nlater\n")]
    public async Task Rg_StreamsAndLeavesStandardInputOwnedByCaller(string script, string output)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([]));

        Assert.True(result.ExitCode == 0, result.StdErr);
        Assert.Equal(output, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task Rg_FindsMatch()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "hello\nworld\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("rg hello /file.txt", tree);

        Assert.Equal("/file.txt:hello\n", result.StdOut);
    }

    [Fact]
    public async Task Rg_LineNumbers()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "a\nb\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("rg -n b /file.txt", tree);

        Assert.Equal("/file.txt:2:b\n", result.StdOut);
    }

    [Fact]
    public async Task Rg_NoLineNumber_ShortOption()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "a\nb\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("rg -n -N b /file.txt", tree);

        Assert.Equal("/file.txt:b\n", result.StdOut);
    }

    [Fact]
    public async Task Rg_FilePatternSearchesVirtualFile()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/patterns.txt", "foo\nbar\n"),
            ("/orders2025.tsv", "foo\nbaz\nbar\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("rg -N -f /patterns.txt /orders2025.tsv", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("/orders2025.tsv:foo\n/orders2025.tsv:bar\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Rg_FilePatternMissingFileReturnsTwo()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "foo\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("rg -f /missing-patterns.txt /file.txt", tree);

        Assert.Equal(2, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal("rg: /missing-patterns.txt: No such file or directory\n", result.StdErr);
    }

    [Fact]
    public async Task Rg_FilePatternMalformedRegexReturnsTwo()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/patterns.txt", "(\n"),
            ("/file.txt", "foo\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("rg -f /patterns.txt /file.txt", tree);

        Assert.Equal(2, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.StartsWith("rg: regex parse error: ", result.StdErr);
    }

    [Fact]
    public async Task Rg_IgnoreCase()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "Hello\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("rg -i hello /file.txt", tree);

        Assert.Equal("/file.txt:Hello\n", result.StdOut);
    }

    [Fact]
    public async Task Rg_CaseModesFollowCommandLineOrder()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "HELLO\nhello\n")
        ]);

        await using var caseSensitive = await EndToEndHarness.RunScriptAsync("rg -i -s hello /file.txt", tree);
        await using var ignoreCase = await EndToEndHarness.RunScriptAsync("rg -s -i hello /file.txt", tree);

        Assert.Equal("/file.txt:hello\n", caseSensitive.StdOut);
        Assert.Equal("/file.txt:HELLO\n/file.txt:hello\n", ignoreCase.StdOut);
    }

    [Fact]
    public async Task Rg_NoMessagesSuppressesFileErrorsButNotPatternErrors()
    {
        var tree = EndToEndHarness.BuildTree([]);

        await using var missing = await EndToEndHarness.RunScriptAsync("rg --no-messages hello /missing.txt", tree);
        await using var badPattern = await EndToEndHarness.RunScriptAsync("rg --no-messages '(' /missing.txt", tree);

        Assert.Equal(2, missing.ExitCode);
        Assert.Equal(string.Empty, missing.StdErr);
        Assert.Equal(2, badPattern.ExitCode);
        Assert.StartsWith("rg: regex parse error: ", badPattern.StdErr);
    }

    [Fact]
    public async Task Rg_NoMessagesDoesNotSuppressSearchSafetyLimits()
    {
        var files = Enumerable.Range(0, SearchTestTools.FileLimit + 1)
            .Select(index => ($"/dir/{index:D4}.txt", string.Empty));
        var tree = EndToEndHarness.BuildTree(["/dir"], files);

        await using var result = await EndToEndHarness.RunScriptAsync("rg --no-messages hello /dir", tree);

        Assert.Equal(2, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal($"rg: this search would open and read over {SearchTestTools.FileLimit} files\n", result.StdErr);
    }

    [Fact]
    public async Task Rg_GlobIncludeExcludes()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/a.txt", "hello\n"),
            ("/b.log", "hello\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("rg -g /a.txt hello /", tree);

        Assert.Equal("/a.txt:hello\n", result.StdOut);
    }

    [Fact]
    public async Task Rg_GlobInclude_QuotedPatternIsLiteral()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/a.txt", "hello\n"),
            ("/b.txt", "hello\n"),
            ("/note.md", "hello\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("rg -g '*.txt' hello /", tree);

        var lines = result.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.Contains("/a.txt:hello", lines);
        Assert.Contains("/b.txt:hello", lines);
    }

    [Fact]
    public async Task Rg_GlobInclude_MixedQuotedPatternTreatsQuotedStarLiterally()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/a1.txt", "hello\n"),
            ("/b1.txt", "hello\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("rg -g /a'*'.txt hello /", tree);

        var lines = result.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var single = Assert.Single(lines);
        Assert.Equal("/a1.txt:hello", single);
    }

    [Fact]
    public async Task Rg_HiddenFilesRequireFlag()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/.hidden.txt", "hello\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("rg hello /", tree);

        Assert.Equal(string.Empty, result.StdOut);

        await using var hiddenResult = await EndToEndHarness.RunScriptAsync("rg --hidden hello /", tree);

        Assert.Equal("/.hidden.txt:hello\n", hiddenResult.StdOut);
    }

    [Fact]
    public async Task Rg_HiddenFiles_ShortOption()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/.hidden.txt", "hello\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("rg -. hello /", tree);

        Assert.Equal("/.hidden.txt:hello\n", result.StdOut);
    }

    [Fact]
    public async Task Rg_FilesWithMatches()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "hello\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("rg --files-with-matches hello /", tree);

        Assert.Equal("/file.txt\n", result.StdOut);
    }

    [Fact]
    public async Task Rg_FilesWithMatches_ShortOption()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "hello\n"),
            ("/other.txt", "bye\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("rg -l hello /", tree);

        Assert.Equal("/file.txt\n", result.StdOut);
    }

    [Fact]
    public async Task Rg_ListFiles()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "hello\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("rg --files /", tree);

        Assert.Equal("/file.txt\n", result.StdOut);
    }

    [Fact]
    public async Task Rg_DoubleQuotedIncompleteUnicodeEscape_MatchesLiteralText()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/src/file.src", "displayName = \"\\uD83\"\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync(
            """rg -n --glob "**/*.src" -S "displayName\s*=.*(\\uD83)" /""",
            tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("/src/file.src:1:displayName = \"\\uD83\"\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Rg_Pcre2_LongOption_MatchesPcreSyntax()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "Saturday\nSunday\nMonday\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("rg --pcre2 '(?|(Sat)ur|(Sun))day' /file.txt", tree);

        Assert.Equal("/file.txt:Saturday\n/file.txt:Sunday\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Rg_Pcre2_ShortOption_MatchesPcreSyntax()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "Saturday\nSunday\nMonday\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("rg -P '(?|(Sat)ur|(Sun))day' /file.txt", tree);

        Assert.Equal("/file.txt:Saturday\n/file.txt:Sunday\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }
}
