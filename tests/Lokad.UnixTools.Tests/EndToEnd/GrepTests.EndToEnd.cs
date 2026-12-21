using System;
using System.Text;
using System.Threading.Tasks;

namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class GrepTestsEndToEnd
{
    [Fact]
    public async Task Grep_TryParse_ReturnsNullWhenNotGrep()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "hello world\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("cat /file.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("hello world\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Grep_FindsMatchInFile()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "hello world\nbye\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep world /file.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("hello world\n", result.StdOut);
    }

    [Fact]
    public async Task Grep_NoMatchReturnsOne()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "hello\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep world /file.txt", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
    }

    [Fact]
    public async Task Grep_QuietSuppressesOutputAndReturnsMatchStatus()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "hello world\nbye\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep -q world /file.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
    }

    [Fact]
    public async Task Grep_QuietWorksInPipeline()
    {
        await using var result = await EndToEndHarness.RunScriptAsync("echo hello world | grep -q world", EndToEndHarness.BuildTree([]));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
    }

    [Fact]
    public async Task Grep_QuietDrivesConditionalBranch()
    {
        var script = @"if echo 'label: ""Monday""' | grep -q 'label: ""Monday""'; then echo OK; else echo MISSING; fi";

        await using var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([]));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("OK\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Grep_LineNumbersIncludeLineIndex()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "first\nsecond\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep -n second /file.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("2:second\n", result.StdOut);
    }

    [Fact]
    public async Task Grep_DuplicateLineNumberOptionsAreIdempotent()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "first\nsecond\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep -n second -n /file.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("2:second\n", result.StdOut);
    }

    [Fact]
    public async Task Grep_LineNumberAfterPatternIsParsedAsOption()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "first\nsecond\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep second -n /file.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("2:second\n", result.StdOut);
    }

    [Fact]
    public async Task Grep_DuplicateLongLineNumberOptionsAreIdempotent()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "first\nsecond\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync(
            "grep --line-number second --line-number /file.txt",
            tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("2:second\n", result.StdOut);
    }

    [Fact]
    public async Task Grep_ListFilesOnlyOutputsPath()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "match\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep -l match /file.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("/file.txt\n", result.StdOut);
    }

    [Fact]
    public async Task Grep_IgnoreCaseMatches()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "Hello\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep -i hello /file.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("Hello\n", result.StdOut);
    }

    [Fact]
    public async Task Grep_LongIgnoreCaseMatches()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "Hello\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep --ignore-case hello /file.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("Hello\n", result.StdOut);
    }

    [Fact]
    public async Task Grep_WordMatchRequiresBoundaries()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "Sample.Text\nSample.TextX\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep -w Sample.Text /file.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("Sample.Text\n", result.StdOut);
    }

    [Fact]
    public async Task Grep_InvertMatchOutputsNonMatchingLines()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "match\nother\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep -v match /file.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("other\n", result.StdOut);
    }

    [Fact]
    public async Task Grep_LongInvertMatchOutputsNonMatchingLines()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "match\nother\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep --invert-match match /file.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("other\n", result.StdOut);
    }

    [Fact]
    public async Task Grep_FixedStringOptionAccepted()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "alpha\nbeta\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep -F alpha /file.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("alpha\n", result.StdOut);
    }

    [Fact]
    public async Task Grep_ExtendedRegexpOptionAccepted()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "alpha\nbeta\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep -E alpha /file.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("alpha\n", result.StdOut);
    }

    [Fact]
    public async Task Grep_ConflictingMatchersReturnTwo()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "alpha\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep -E -F alpha /file.txt", tree);

        Assert.Equal(2, result.ExitCode);
        Assert.Equal("grep: conflicting matchers specified\n", result.StdErr);
    }

    [Fact]
    public async Task Grep_IgnoreBinaryOptionAccepted()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "alpha\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep -I alpha /file.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("alpha\n", result.StdOut);
    }

    [Fact]
    public async Task Grep_LongFixedStringsOptionAccepted()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "alpha\nbeta\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep --fixed-strings alpha /file.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("alpha\n", result.StdOut);
    }

    [Fact]
    public async Task Grep_FixedPatternFileSearchesSmallPatternFile()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/patterns.txt", "ord-002\nsku-999\n"),
            ("/orders2025.tsv", "ord-001\nord-002\nsku-123\nsku-999\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync(
            "grep -F -f /patterns.txt /orders2025.tsv",
            tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("ord-002\nsku-999\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Grep_MissingPatternFileReturnsTwoAndError()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/orders2025.tsv", "ord-002\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync(
            "grep -F --file /missing-patterns.txt /orders2025.tsv",
            tree);

        Assert.Equal(2, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal("grep: /missing-patterns.txt: No such file or directory\n", result.StdErr);
    }

    [Fact]
    public async Task Grep_LongExtendedRegexpOptionAccepted()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "alpha\nbeta\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep --extended-regexp alpha /file.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("alpha\n", result.StdOut);
    }

    [Fact]
    public async Task Grep_RecursiveTraversalIncludesFilenames()
    {
        var tree = EndToEndHarness.BuildTree(
            ["/dir", "/dir/sub"],
            [
                ("/dir/a.txt", "hi\n"),
                ("/dir/sub/b.txt", "hi\n")
            ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep -r hi /dir", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("/dir/a.txt:hi\n", result.StdOut);
        Assert.Contains("/dir/sub/b.txt:hi\n", result.StdOut);
    }

    [Fact]
    public async Task Grep_RecursiveLongFlagTraversesDirectory()
    {
        var tree = EndToEndHarness.BuildTree(
            ["/dir", "/dir/sub"],
            [
                ("/dir/sub/file.txt", "hi\n")
            ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep --recursive hi /dir", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("/dir/sub/file.txt:hi\n", result.StdOut);
    }

    [Fact]
    public async Task Grep_ShortRTraversesDirectory()
    {
        var tree = EndToEndHarness.BuildTree(
            ["/dir", "/dir/sub"],
            [
                ("/dir/sub/file.txt", "hi\n")
            ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep -R hi /dir", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("/dir/sub/file.txt:hi\n", result.StdOut);
    }

    [Fact]
    public async Task Grep_ExcludeDirectorySkipsMatches()
    {
        var tree = EndToEndHarness.BuildTree(
            ["/dir", "/dir/sub"],
            [
                ("/dir/a.txt", "hi\n"),
                ("/dir/sub/b.txt", "hi\n")
            ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep -r --exclude-dir=sub hi /dir", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("/dir/a.txt:hi\n", result.StdOut);
    }

    [Fact]
    public async Task Grep_ExcludeDirLongFlagSkipsDirectory()
    {
        var tree = EndToEndHarness.BuildTree(
            ["/dir", "/dir/skip"],
            [
                ("/dir/skip/file.txt", "hit\n")
            ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep --recursive --exclude-dir=skip hit /dir", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
    }

    [Fact]
    public async Task Grep_MissingFileReturnsTwoAndError()
    {
        var tree = EndToEndHarness.BuildTree([]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep needle /missing.txt", tree);

        Assert.Equal(2, result.ExitCode);
        Assert.Equal("grep: /missing.txt: No such file or directory\n", result.StdErr);
    }

    [Fact]
    public async Task Grep_DirectoryWithoutRecursiveReturnsTwo()
    {
        var tree = EndToEndHarness.BuildTree(["/dir"], []);

        await using var result = await EndToEndHarness.RunScriptAsync("grep needle /dir", tree);

        Assert.Equal(2, result.ExitCode);
        Assert.Equal("grep: /dir: Is a directory\n", result.StdErr);
    }

    [Fact]
    public async Task Grep_ReadsFromStandardInputWhenNoPaths()
    {
        var tree = EndToEndHarness.BuildTree([]);
        var standardInput = Encoding.UTF8.GetBytes("needle\nother\n");

        await using var result = await EndToEndHarness.RunScriptAsync("grep needle", tree, standardInput);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("needle\n", result.StdOut);
    }

    [Theory]
    [InlineData("-h hit /a /b", "hit\nhit\n")]
    [InlineData("--no-filename -c hit /a /b", "1\n1\n")]
    [InlineData("-rhn hit /dir", "2:hit\n")]
    [InlineData("-HhH hit /a", "/a:hit\n")]
    [InlineData("-h --with-filename --no-filename hit /a /b", "hit\nhit\n")]
    [InlineData("--no-filename -H hit /a", "/a:hit\n")]
    [InlineData("-hl hit /a /b", "/a\n/b\n")]
    [InlineData("-H -e -h /a", "/a:-h\n")]
    public async Task Grep_LastFilenameOptionControlsPrefixes(string arguments, string expected)
    {
        var tree = EndToEndHarness.BuildTree([
            ("/a", "hit\n-h\n"),
            ("/b", "hit\n"),
            ("/dir/sub/file", "before\nhit\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep " + arguments, tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task Grep_WithFilenameFlagPrefixesInputName()
    {
        var tree = EndToEndHarness.BuildTree([]);
        var standardInput = Encoding.UTF8.GetBytes("needle\n");

        await using var result = await EndToEndHarness.RunScriptAsync("grep -H needle", tree, standardInput);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("(standard input):needle\n", result.StdOut);
    }

    [Fact]
    public async Task Grep_LongLineNumberFlagEmitsLineNumbers()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "first\nsecond\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep --line-number second /file.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("2:second\n", result.StdOut);
    }

    [Fact]
    public async Task Grep_LongWithFilenamePrefixesInputName()
    {
        var tree = EndToEndHarness.BuildTree([]);
        var standardInput = Encoding.UTF8.GetBytes("needle\n");

        await using var result = await EndToEndHarness.RunScriptAsync("grep --with-filename needle", tree, standardInput);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("(standard input):needle\n", result.StdOut);
    }

    [Fact]
    public async Task Grep_LongFilesWithMatchesOutputsPathOnly()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "match\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep --files-with-matches match /file.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("/file.txt\n", result.StdOut);
    }

    [Fact]
    public async Task Grep_MaxCountShortOptionLimitsMatchesPerFile()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "match1\nmatch2\nmatch3\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep -m 2 match /file.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("match1\nmatch2\n", result.StdOut);
    }

    [Fact]
    public async Task Grep_MaxCountLongOptionLimitsMatchesPerFile()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "match1\nmatch2\nmatch3\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep --max-count=1 match /file.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("match1\n", result.StdOut);
    }

    [Fact]
    public async Task Grep_GroupedShortOptionsAreApplied()
    {
        var tree = EndToEndHarness.BuildTree([]);
        var standardInput = Encoding.UTF8.GetBytes("needle\n");

        await using var result = await EndToEndHarness.RunScriptAsync("grep -nH needle", tree, standardInput);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("(standard input):1:needle\n", result.StdOut);
    }

    [Fact]
    public async Task Grep_DoubleDashStopsOptionParsing()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "-n\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep -- -n /file.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("-n\n", result.StdOut);
    }

    [Fact]
    public async Task Grep_ExcludeFileSkipsMatch()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/skip.txt", "match\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep --exclude=skip.txt match /skip.txt", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
    }

    [Fact]
    public async Task Grep_IncludeGlobsLimitRecursiveSearch()
    {
        var tree = EndToEndHarness.BuildTree(
            ["/dir"],
            [
                ("/dir/a.src", "match\n"),
                ("/dir/b.cfg", "match\n"),
                ("/dir/c.txt", "match\n")
            ]);

        await using var result = await EndToEndHarness.RunScriptAsync(
            "grep -Rn --include='*.src' --include='*.cfg' match /dir",
            tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("/dir/a.src:1:match\n/dir/b.cfg:1:match\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Grep_ExcludeGlobsSkipMatchingFiles()
    {
        var tree = EndToEndHarness.BuildTree(
            ["/dir"],
            [
                ("/dir/keep.txt", "match\n"),
                ("/dir/skip.log", "match\n")
            ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep -r --exclude='*.log' match /dir", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("/dir/keep.txt:match\n", result.StdOut);
    }

    [Fact]
    public async Task Grep_NoMessagesSuppressesMissingFileDiagnostic()
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "grep -s match /missing.txt",
            EndToEndHarness.BuildTree([]));

        Assert.Equal(2, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Grep_TextOptionWorksInShortOptionGroup()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "first\nmatch\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep -an match /file.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("2:match\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Grep_InvalidOptionReturnsTwo()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "match\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep -J match /file.txt", tree);

        Assert.Equal(2, result.ExitCode);
        Assert.Equal("grep: unknown short option `-J`\n", result.StdErr);
    }

    [Fact]
    public async Task Grep_RecursiveNullFileListSkipsBinaryExtensionAndFiltersNames()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/src/keep.src", "needle\n"),
            ("/src/binary.pdf", "needle\n"),
            ("/src/ignored.txt", "needle\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync(
            "grep -RIlZ --include='*.src' --include='*.pdf' needle /src",
            tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("/src/keep.src\0", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Grep_PerlOnlyMatchingWorksInAPipeline()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "id=42\nid=x\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync(
            "grep -Po '(?<=id=)\\d+' /file.txt | head -n1",
            tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("42\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Grep_OnlyMatchingOrdersPatternFileMatchesFromLeftToRight()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/patterns.txt", "a\nb\n"),
            ("/file.txt", "ba\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync(
            "grep -o -f /patterns.txt /file.txt",
            tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("b\na\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Grep_InvalidLongOptionReturnsTwo()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "match\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep --nope match /file.txt", tree);

        Assert.Equal(2, result.ExitCode);
        Assert.Equal("grep: unknown option `--nope`\n", result.StdErr);
    }

    [Fact]
    public async Task Grep_InvalidLongOptionWithValueReturnsTwo()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "match\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep --nope=value match /file.txt", tree);

        Assert.Equal(2, result.ExitCode);
        Assert.Equal("grep: unknown option `--nope`\n", result.StdErr);
    }

    [Fact]
    public async Task Grep_MaxCountMissingValueReturnsTwo()
    {
        var tree = EndToEndHarness.BuildTree([]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep -m match", tree);

        Assert.Equal(2, result.ExitCode);
        Assert.Equal("grep: invalid value `match` for `-m`\n", result.StdErr);
    }

    [Fact]
    public async Task Grep_MaxCountInvalidValueReturnsTwo()
    {
        var tree = EndToEndHarness.BuildTree([]);

        await using var result = await EndToEndHarness.RunScriptAsync("grep --max-count=nope match", tree);

        Assert.Equal(2, result.ExitCode);
        Assert.Equal("grep: invalid value `nope` for `--max-count`\n", result.StdErr);
    }
}
