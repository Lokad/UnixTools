using System;
using System.Text;
using System.Threading.Tasks;

namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class GrepTestsEndToEnd
{
    [Theory]
    [InlineData("", "78FF0A78EFBFBD0A", "")]
    [InlineData(" >&2", "", "78FF0A78EFBFBD0A")]
    public async Task TextSearchPipeKeepsInvalidBytesDistinctFromReplacementCharacters(
        string redirect, string stdout, string stderr)
    {
        var input = new byte[] { (byte)'x', 0xff, 10, (byte)'x', 0xef, 0xbf, 0xbd, 10 };
        await using var result = await EndToEndHarness.RunScriptAsync(
            "set -o pipefail; grep -aF x - | rg -aF x -" + redirect, EndToEndHarness.BuildTree([]), input);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(Convert.FromHexString(stdout), result.Host.StandardOutput.Content.ToArray());
        Assert.Equal(Convert.FromHexString(stderr), result.Host.StandardError.Content.ToArray());
    }

    [Fact]
    public async Task DenseFileOutputStopsWhenHeadClosesThePipe()
    {
        var content = string.Concat(Enumerable.Repeat("x matched row\n", 100_000));
        var tree = EndToEndHarness.BuildTree([("/input", content)]);
        await using var result = await EndToEndHarness.RunScriptAsync("grep -F x input | head -n1", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("x matched row\n", result.StdOut);
        Assert.Empty(result.StdErr);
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
    public async Task Grep_GroupedShortOptionsAreApplied()
    {
        var tree = EndToEndHarness.BuildTree([]);
        var standardInput = Encoding.UTF8.GetBytes("needle\n");

        await using var result = await EndToEndHarness.RunScriptAsync("grep -nH needle", tree, standardInput);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("(standard input):1:needle\n", result.StdOut);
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
    public async Task Grep_QuotedInvalidCountStillFailsBeforeAValidOverride()
    {
        var tree = EndToEndHarness.BuildTree([]);
        await using var result = await EndToEndHarness.RunScriptAsync(
            "echo match | grep --max-count='two words' -m1 match", tree);

        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Contains("two words", result.StdErr);
    }

    [Fact]
    public async Task Grep_ExpandedPatternAndLeadingDashSurviveRedirection()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/work/a file", "no\ntwo words\n-dash\n")
        ]);
        await using var result = await EndToEndHarness.RunScriptAsync(
            "cd /work && needle=\"two words\" && grep -nF -e \"$needle\" -e -dash -- \"a file\" > hits && cat hits", tree);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("2:two words\n3:-dash\n"u8.ToArray(), result.Host.StandardOutput.Content.ToArray());
        Assert.Empty(result.Host.StandardError.Content.ToArray());
    }

    [Fact]
    public async Task Grep_PipedPatternsSelectFromAQuotedFile()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/work/a file", "red\nred\nblue\n")
        ]);
        await using var result = await EndToEndHarness.RunScriptAsync(
            "cd /work && printf \"red\\n\" | grep -Ff - \"a file\" | uniq -c", tree);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("      2 red\n"u8.ToArray(), result.Host.StandardOutput.Content.ToArray());
        Assert.Empty(result.Host.StandardError.Content.ToArray());
    }

    [Fact]
    public async Task Grep_NoMatchStatusReachesTheFallbackBranch()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/work/a file", "red\n")
        ]);
        await using var result = await EndToEndHarness.RunScriptAsync(
            "cd /work && grep -qF missing \"a file\" || printf \"status=%d\\n\" \"$?\"", tree);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("status=1\n"u8.ToArray(), result.Host.StandardOutput.Content.ToArray());
        Assert.Empty(result.Host.StandardError.Content.ToArray());
    }
}
