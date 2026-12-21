using System.Threading.Tasks;

namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class RgOptionTests
{
    [Theory]
    [InlineData("rg -nF -e 'alpha.*' -e beta /input", "/input:1:alpha.*\n/input:2:beta\n", 0)]
    [InlineData("rg -n --regexp='^alpha' --regexp 'ta$' /input", "/input:1:alpha.*\n/input:2:beta\n", 0)]
    [InlineData("rg -n -e '^beta$' -f /patterns /input", "/input:2:beta\n/input:3:gamma\n", 0)]
    [InlineData("rg -n -f /patterns -e '^beta$' /input", "/input:2:beta\n/input:3:gamma\n", 0)]
    [InlineData("rg -o -f /patterns -e gam /input", "/input:gamma\n", 0)]
    [InlineData("rg -o -e gam -f /patterns /input", "/input:gam\n", 0)]
    [InlineData("rg -oF -f /patterns -e gam /input", "/input:gamma\n", 0)]
    [InlineData("rg -oP -f /patterns -e gam /input", "/input:gamma\n", 0)]
    [InlineData("rg -o -e beta -f /patterns -e gam /input", "/input:beta\n/input:gamma\n", 0)]
    [InlineData("rg -co -f /patterns -e 'gam|ma' /input", "/input:1\n", 0)]
    [InlineData("rg -nF -e-dash /input", "/input:4:-dash\n", 0)]
    [InlineData("rg -nF -e --help /input", "/input:5:--help\n", 0)]
    [InlineData("rg -nF -- --help /input", "/input:5:--help\n", 0)]
    [InlineData("rg -nF -e gamma -- --help", "--help:1:gamma\n", 0)]
    [InlineData("rg -nF -e nomatch -e '' /patterns", "/patterns:1:gamma\n", 0)]
    [InlineData("rg -n -e '^beta$' -e '^gamma$'", "1:beta\n3:gamma\n", 0)]
    [InlineData("rg -e nomatch /input", "", 1)]
    public async Task ExplicitPatternsCombineWithoutConsumingSearchPaths(string script, string expected, int exitCode)
    {
        var tree = EndToEndHarness.BuildTree([
            ("/input", "alpha.*\nbeta\ngamma\n-dash\n--help\n"),
            ("/patterns", "gamma\n"),
            ("/--help", "gamma\n")]);
        await using var result = await EndToEndHarness.RunScriptAsync(script, tree, "beta\nskip\ngamma\n"u8.ToArray());

        Assert.Equal(exitCode, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("rg -e", "rg:")]
    [InlineData("rg -e alpha -e '[' /input", "regex parse error")]
    public async Task ExplicitPatternErrorsKeepExitStatusTwo(string script, string diagnostic)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script,
            EndToEndHarness.BuildTree([("/input", "alpha\n")]));

        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Contains(diagnostic, result.StdErr);
    }

    [Theory]
    [InlineData("aa\nab\n", "-UPn -m 2 '^a'", "1:aa\n")]
    [InlineData("aa\nab\n", "-Un -m 2 '^a'", "1:aa\n")]
    [InlineData("aa\nab\n", "-UPc -m 2 '^a'", "1\n")]
    [InlineData("aa\nab\n", "-UPno -m 2 '^a'", "1:a\n")]
    [InlineData("a a\na\n", "-Uc -m 2 '^'", "1\n")]
    [InlineData("a\nb\n", "-UPn 'a|(?<=a\\n)b'", "1:a\n")]
    [InlineData("a\nb\n", "-UPc 'a|(?<=a\\n)b'", "1\n")]
    [InlineData("a\nb\n", "-UPno 'a|(?<=a\\n)b'", "1:a\n")]
    [InlineData("aa\nbb\n", "-UPn -m 2 'a*'", "1:aa\n")]
    [InlineData("aa\nbb\n", "-UPc -m 2 'a*'", "1\n")]
    [InlineData("a\nb\n", "-UPn '(?s)\\A.'", "1:a\n2:b\n")]
    [InlineData("a\nb\n", "-UPc '(?s)\\A.'", "1\n")]
    [InlineData("a\nb\n", "-UPno '(?s)\\A.'", "1:a\n")]
    [InlineData("a\n\nb\n", "-UPno 'a|(?<=\\n\\n)b'", "1:a\n3:b\n")]
    [InlineData("aa\nab\n", "-Pco '^a'", "2\n")]
    [InlineData("last", "-UPno '$'", "1:last\n")]
    public async Task MultilineSelectionRestartsAssertionsBeforeCountingAndPrinting(
        string input, string arguments, string expected)
    {
        await using var result = await EndToEndHarness.RunScriptAsync("rg " + arguments,
            EndToEndHarness.BuildTree([]), System.Text.Encoding.UTF8.GetBytes(input));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-A-1")]
    [InlineData("-B -1")]
    [InlineData("-C -1")]
    [InlineData("--after-context=-1")]
    [InlineData("--before-context -1")]
    [InlineData("--context=-1 -A1 -B1")]
    public async Task NegativeContextCountsAreRejected(string arguments)
    {
        await using var result = await EndToEndHarness.RunScriptAsync("rg " + arguments + " hit",
            EndToEndHarness.BuildTree([]), "hit\n"u8.ToArray());

        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Contains("context", result.StdErr);
    }

    [Theory]
    [InlineData("-n -A1 hit", "2:hit hit\n3-tail\n--\n6:hit\n7-end\n")]
    [InlineData("-no -B1 hit", "1-first\n2:hit\n2:hit\n--\n5-before\n6:hit\n")]
    [InlineData("-Uno -C1 'hit|tail\\ngap'", "1-first\n2:hit\n2:hit\n3:tail\n4:gap\n5-before\n6:hit\n7-end\n")]
    [InlineData("-Un -A1 'hit\\ntail|end'", "2:hit hit\n3:tail\n4-gap\n--\n7:end\n")]
    [InlineData("-n -C0 hit", "2:hit hit\n6:hit\n")]
    public async Task ContextSeparatesDisjointGroupsAndKeepsSurroundingLinesWhole(string arguments, string expected)
    {
        var input = "first\nhit hit\ntail\ngap\nbefore\nhit\nend\n"u8.ToArray();
        await using var result = await EndToEndHarness.RunScriptAsync("rg " + arguments, EndToEndHarness.BuildTree([]), input);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-n -C1", "/a:1:hit\n/a-2-after\n--\n/b-1-before\n/b:2:hit\n")]
    [InlineData("-UI -C1", "hit\nafter\n--\nbefore\nhit\n")]
    public async Task ContextSeparatesFilesWithOutput(string options, string expected)
    {
        var tree = EndToEndHarness.BuildTree([("/a", "hit\nafter\n"), ("/skip", "miss\n"), ("/b", "before\nhit\n")]);
        await using var result = await EndToEndHarness.RunScriptAsync("rg " + options + " hit /a /skip /b", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-A1 hit", "hit\nafter\n")]
    [InlineData("--before-context 1 hit", "before\nhit\n")]
    [InlineData("-C2 --after-context=0 hit", "first\nbefore\nhit\n")]
    [InlineData("-B1 --context=2 hit", "before\nhit\nafter\nlast\n")]
    [InlineData("-B2 -A1 hit", "first\nbefore\nhit\nafter\n")]
    [InlineData("-U -B1 'hit\\nafter'", "before\nhit\nafter\n")]
    [InlineData("-U -A1 'before\\nhit'", "before\nhit\nafter\n")]
    [InlineData("-U -C2 -B0 'before\\nhit'", "before\nhit\nafter\nlast\n")]
    [InlineData("-U -B1 -A2 'first\\nbefore|after\\nlast'", "first\nbefore\nhit\nafter\nlast\n")]
    public async Task ContextUsesIndependentBeforeAndAfterCounts(string arguments, string expected)
    {
        var input = System.Text.Encoding.UTF8.GetBytes("first\nbefore\nhit\nafter\nlast\n");
        await using var result = await EndToEndHarness.RunScriptAsync("rg " + arguments, EndToEndHarness.BuildTree([]), input);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("hit hit\nskip\n", "-UFwco -m 1 -f /patterns", "hit\n", "2\n", 0)]
    [InlineData("hit hit\nskip\n", "-UFwco -m 1 -f /patterns", "\nhit\n", "2\n", 0)]
    [InlineData("hit\nβ\n", "-UFwvq 'hit\nβ'", "", "", 1)]
    [InlineData("hit\nβx\n", "-UFwvq 'hit\nβ'", "", "", 0)]
    [InlineData("hit K\nskip\n", "-UFwico -m 1 -f /patterns", "\nhit\nk\n", "2\n", 0)]
    [InlineData("z\nz\n", "-UFwvq -f /patterns", "zzzzzz\nz\n", "", 1)]
    [InlineData("z\nz\n", "-UFwvq -f /patterns", "\nzzzzzz\nz\n", "", 1)]
    [InlineData("z\nz\nskip\n", "-UFwvn -m 1 -f /patterns", "zzzzzz\nz\n", "3:skip\n", 0)]
    [InlineData("z\nz\nskip\n", "-UFwvn -m 1 -f /patterns", "\nzzzzzz\nz\n", "3:skip\n", 0)]
    public async Task BoundedFixedMultilineSearchPreservesLookahead(
        string input, string arguments, string patterns, string expected, int exitCode)
    {
        await using var result = await EndToEndHarness.RunScriptAsync("rg " + arguments,
            EndToEndHarness.BuildTree([("/patterns", patterns)]), System.Text.Encoding.UTF8.GetBytes(input));

        Assert.Equal(exitCode, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("skip\nhit\n", "-UPvq", false, "")]
    [InlineData("skip\nhit\n", "-UPvq", true, "")]
    [InlineData("skip\nhit\n", "-UPvl", false, "<stdin>\n")]
    [InlineData("skip\nhit\n", "-UPvl", true, "/input\n")]
    [InlineData("skip\nhit\n", "-UPc -m 1", false, "1\n")]
    [InlineData("skip\nhit\n", "-UPc -m 1", true, "/input:1\n")]
    [InlineData("skip\nhit\n", "-UPvc -m 1", false, "1\n")]
    [InlineData("skip\nhit\n", "-UPvc -m 1", true, "/input:1\n")]
    [InlineData("hit\nskip\n", "-UPvq", false, "")]
    [InlineData("hit\nskip\n", "-UPvl", true, "/input\n")]
    public async Task MultilineSearchStopsBeforeIrrelevantRegexFailure(
        string prefix, string arguments, bool file, string expected)
    {
        var input = prefix + new string('a', 4000) + "!\n";
        var tree = EndToEndHarness.BuildTree(file ? [("/input", input)] : []);
        await using var result = await EndToEndHarness.RunScriptAsync(
            "rg " + arguments + " 'hit|^(a+)+$'" + (file ? " /input" : ""), tree,
            file ? System.Array.Empty<byte>() : System.Text.Encoding.UTF8.GetBytes(input));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("hit hit\n", "hit|^(a+)+$", "-UPc", "2\n")]
    [InlineData("hit\nnext\n", "hit(?=\\nnext)|^(a+)+$", "-UPc", "1\n")]
    [InlineData("hit\nnext\n", "hit\\nnext|^(a+)+$", "-UPn", "1:hit\n2:next\n")]
    [InlineData("hit\nnext\n", "(?<=hit\\n)next|^(a+)+$", "-UPc", "1\n")]
    [InlineData("\nhit\n", "hit|^(a+)+$", "-UPvc", "1\n")]
    [InlineData("hit\n", "^|^(a+)+$", "-UPc", "1\n")]
    [InlineData("hit\n", "(*NO_JIT)hit|^(a+)+$", "-UPc", "1\n")]
    [InlineData("skip\nhit\n", "(*NO_JIT)hit|^(a+)+$", "-UPvc", "1\n")]
    [InlineData("é\n", ".|^(a+)+$", "-UPc", "1\n")]
    [InlineData("xx\n", "(x){2}|^(a+)+$", "-UPc", "1\n")]
    [InlineData("xx\n", "(*NO_JIT)(x){2}|^(a+)+$", "-UPc", "1\n")]
    public async Task MultilineMatchLimitPreservesMatchingWithinLastSelectedLine(
        string prefix, string pattern, string arguments, string expected)
    {
        var input = System.Text.Encoding.UTF8.GetBytes(prefix + new string('a', 4000) + "!\n");
        await using var result = await EndToEndHarness.RunScriptAsync("rg " + arguments + " -m 1 '" + pattern + "'",
            EndToEndHarness.BuildTree([]), input);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task MultilineMatchLimitStillReportsFailureWithinSelectedLine()
    {
        var input = System.Text.Encoding.UTF8.GetBytes("hit " + new string('a', 4000) + "!\n");
        await using var result = await EndToEndHarness.RunScriptAsync("rg -UPc -m 1 'hit|(a+)+$'",
            EndToEndHarness.BuildTree([]), input);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("regex matching failed", result.StdErr);
        Assert.Empty(result.StdOut);
    }

    [Theory]
    [InlineData("hit hit\nhit\n", "-UPc -m 2 hit", "2\n")]
    [InlineData("hit hit\nhit\n", "-UPn -m 2 hit", "1:hit hit\n")]
    [InlineData("hit hit\nhit\n", "-UPno -m 2 hit", "1:hit\n1:hit\n")]
    [InlineData("hit hit\nhit\n", "-Uc -m 2 'hit|a\\nb'", "2\n")]
    [InlineData("hit hit\nhit\n", "-Un -m 2 'hit|a\\nb'", "1:hit hit\n")]
    [InlineData("hit hit\nhit\n", "-Uc -m 2 hit", "2\n")]
    [InlineData("hit hit\nhit\n", "-Uco -m 2 hit", "3\n")]
    [InlineData("a b\nc\nd\ne\n", "-UPn -m 1 -C 1 'a|b\\nc'", "1:a b\n2-c\n")]
    [InlineData("a b\nc\nd\ne\n", "-UPno -m 1 'a|b\\nc'", "1:a\n1:b\n")]
    [InlineData("a b\nc\nd\ne\n", "-UPc -m 1 'a|b\\nc'", "2\n")]
    [InlineData("a b\nc\nd\ne\n", "-UPno -m 2 'a|b\\nc'", "1:a\n1:b\n2:c\n")]
    [InlineData("a\nb c\nd\n", "-UPc -m 1 'a\\nb|c|d'", "2\n")]
    [InlineData("a\nb c\nd\n", "-UPno -m 1 'a\\nb|c|d'", "1:a\n2:b\n2:c\n")]
    [InlineData("a\nb c\nd\n", "-UPn -m 2 'a\\nb|c|d'", "1:a\n2:b c\n")]
    public async Task MultilineMatchLimitKeepsFinalSelectedLines(
        string input, string arguments, string expected)
    {
        await using var result = await EndToEndHarness.RunScriptAsync("rg " + arguments,
            EndToEndHarness.BuildTree([]), System.Text.Encoding.UTF8.GetBytes(input));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("a\nb\n", "-UPv '\\G.'", "", 1)]
    [InlineData("a\nb\n", "-UPvc '\\G.'", "", 1)]
    [InlineData("ab\nab\n", "-UPvn '\\Aa'", "", 1)]
    [InlineData("ab\nab\n", "-Uvn '\\Aa'", "", 1)]
    [InlineData("a b\nc\n", "-UPvn 'a|b\\nc'", "2:c\n", 0)]
    [InlineData("a\nb\n", "-UPvn 'a|(?<=a\\n)b'", "2:b\n", 0)]
    [InlineData("a\nb", "-UPvc '^a|$'", "", 1)]
    [InlineData("a\nb\n", "-UPvc 'a\\n|^'", "", 1)]
    public async Task InvertedMultilineSearchRestartsAfterExcludedLines(
        string input, string arguments, string expected, int exitCode)
    {
        await using var result = await EndToEndHarness.RunScriptAsync("rg " + arguments,
            EndToEndHarness.BuildTree([]), System.Text.Encoding.UTF8.GetBytes(input));

        Assert.Equal(exitCode, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-UPvc -m 1 z", "1\n")]
    [InlineData("-UPvn -m 1 z", "1:a\n")]
    [InlineData("-UPvc -m 1 '^a$'", "1\n")]
    [InlineData("-Uvc -m 1 z", "1\n")]
    public async Task InvertedMultilineLimitCountsSelectedLines(string arguments, string expected)
    {
        // Keep -m as a selected-line limit even where native multiline PCRE
        // stops excluding matches and selects the rest of the input instead.
        await using var result = await EndToEndHarness.RunScriptAsync("rg " + arguments,
            EndToEndHarness.BuildTree([]), "a\nb\na\nc\n"u8.ToArray());

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task InvertedMultilineSummaryCountsSelectedLines()
    {
        // A blank line stops this anchored search; both remaining lines are selected.
        // Do not rematch the final line and turn its two characters into two counts.
        await using var result = await EndToEndHarness.RunScriptAsync("rg -UPvc '\\G.'",
            EndToEndHarness.BuildTree([]), "aa\n\naa\n"u8.ToArray());

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("2\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-Pco", "(?!.)", "1\n")]
    [InlineData("-UPco", "(?!.)", "1\n")]
    [InlineData("-UPco", "(?<!.)", "2\n")]
    [InlineData("-UPco", "(?!\\b)", "2\n")]
    [InlineData("-UPco", "(?!\\B)", "3\n")]
    public async Task PreservesNegativeAssertionsAroundUnicode(string arguments, string pattern, string expected)
    {
        await using var result = await EndToEndHarness.RunScriptAsync("rg " + arguments + " '" + pattern + "'",
            EndToEndHarness.BuildTree([]), System.Text.Encoding.UTF8.GetBytes("éβ\n"));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-c hit", "2\n", 0)]
    [InlineData("--count hit", "2\n", 0)]
    [InlineData("-cn hit", "2\n", 0)]
    [InlineData("-cv hit", "1\n", 0)]
    [InlineData("-co hit", "3\n", 0)]
    [InlineData("-c -m 1 hit", "1\n", 0)]
    [InlineData("-cl hit", "<stdin>\n", 0)]
    [InlineData("-cq hit", "", 0)]
    [InlineData("-c absent", "", 1)]
    [InlineData("-U 'hit\\nmiss'", "hit hit\nmiss\n", 0)]
    [InlineData("--multiline -n 'hit\\nmiss'", "1:hit hit\n2:miss\n", 0)]
    [InlineData("-Uo 'hit\\nmiss'", "hit\nmiss\n", 0)]
    [InlineData("-Uc 'hit\\nmiss'", "1\n", 0)]
    [InlineData("-Uv 'hit\\nmiss'", "hit\n", 0)]
    [InlineData("-Uq 'hit\\nmiss'", "", 0)]
    [InlineData("-Ul 'hit\\nmiss'", "<stdin>\n", 0)]
    [InlineData("-U 'hit.miss'", "", 1)]
    [InlineData("-U '(?s)hit.miss'", "hit hit\nmiss\n", 0)]
    [InlineData("-UP 'hit\\nmiss'", "hit hit\nmiss\n", 0)]
    [InlineData("-U '^miss$'", "miss\n", 0)]
    [InlineData("-Uc hit", "2\n", 0)]
    [InlineData("-UPc hit", "3\n", 0)]
    [InlineData("-Uc 'hit|other\\nline'", "3\n", 0)]
    [InlineData("-Uc 'h[it]+|other[\\s]line'", "3\n", 0)]
    [InlineData("-Uc 'h[it]+'", "2\n", 0)]
    [InlineData("-Uc '(?s:hit.)'", "3\n", 0)]
    [InlineData("-Uc '(?s:(?-s:hit.))'", "1\n", 0)]
    [InlineData("-Uc '^'", "3\n", 0)]
    [InlineData("-Uc ''", "3\n", 0)]
    [InlineData("-FUc hit", "2\n", 0)]
    [InlineData("-co '^'", "3\n", 0)]
    [InlineData("-co '.*'", "3\n", 0)]
    [InlineData("-co ''", "17\n", 0)]
    [InlineData("-Fco ''", "17\n", 0)]
    [InlineData("-Uoc '.*'", "3\n", 0)]
    [InlineData("-UPc '.*'", "3\n", 0)]
    public async Task SearchesPipedInput(string arguments, string output, int exitCode)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "printf 'hit hit\\nmiss\\nhit\\n' | rg " + arguments,
            EndToEndHarness.BuildTree([]));

        Assert.Equal(exitCode, result.ExitCode);
        Assert.Equal(output, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("--text", "hit\0tail\n")]
    [InlineData("-a", "hit\0tail\n")]
    [InlineData("-ac", "1\n")]
    [InlineData("-aU", "hit\0tail\n")]
    public async Task SearchesBinaryExtensionAndNulBytes(string arguments, string output)
    {
        var tree = EndToEndHarness.BuildTree([("/input.ref", "hit\0tail\n")]);
        await using var result = await EndToEndHarness.RunScriptAsync("rg " + arguments + " hit /input.ref", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("/input.ref:" + output, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("aa\nb\na\nb", "-Uc '$'", "3\n")]
    [InlineData("aa\nb\na\nb", "-Uo 'a*'", "aa\n\n\na\n\n")]
    [InlineData("éa\n😀b\n", "-Uoc ''", "10\n")]
    [InlineData("éa\n😀b\n", "-UPc ''", "10\n")]
    [InlineData("éa\n😀b\n", "-Uo ''", "\n\n\n\n\n\n\n\n\n\n")]
    [InlineData("last", "-Uo '$'", "last\n")]
    public async Task HandlesEmptyMatchesAndUnterminatedInput(string input, string arguments, string expected)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "rg " + arguments, EndToEndHarness.BuildTree([]), System.Text.Encoding.UTF8.GetBytes(input));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task CountsRepeatedFixedStringOccurrences()
    {
        await using var result = await EndToEndHarness.RunScriptAsync("rg -Fco ' '",
            EndToEndHarness.BuildTree([]), System.Text.Encoding.UTF8.GetBytes(new string(' ', 1_024)));

        Assert.Empty(result.StdErr);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("1024\n", result.StdOut);
    }

    [Theory]
    [InlineData("éa\n", "-Uoc '\\b'", "2\n")]
    [InlineData("éa\n", "-Uc '\\b'", "1\n")]
    [InlineData("éa\n", "-UPc '\\b'", "2\n")]
    [InlineData("αα\n", "-U '\\u03B1*'", "αα\n")]
    [InlineData("αα\n", "-UP '\\x{03B1}*'", "αα\n")]
    [InlineData("a\nb\n", "-U 'a\\x{0A}b'", "a\nb\n")]
    [InlineData(" \n", "-Uc '[[:space:]]'", "2\n")]
    [InlineData("é\n", "-co ''", "3\n")]
    [InlineData("😀\n", "-co '.'", "1\n")]
    [InlineData("aa\nb\naa\nb", "-co ''", "9\n")]
    [InlineData("aa\nb\naa\nb", "-Fco ''", "9\n")]
    [InlineData("hit hit\n", "-Uc '\\p{Greek}*'", "1\n")]
    [InlineData("hit hit\n", "-Uc '(?:hit\\n){0}'", "1\n")]
    [InlineData("x\n", "-UPco '(*NO_JIT)a*'", "2\n")]
    [InlineData("é\n", "-UPco '(*NO_JIT)(?!.)'", "1\n")]
    public async Task PreservesRegexSemanticsForCountsAndMultiline(string input, string arguments, string expected)
    {
        await using var result = await EndToEndHarness.RunScriptAsync("rg " + arguments,
            EndToEndHarness.BuildTree([]), System.Text.Encoding.UTF8.GetBytes(input));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task JsonOverridesCounts()
    {
        await using var result = await EndToEndHarness.RunScriptAsync("printf 'hit\\n' | rg -c --json hit",
            EndToEndHarness.BuildTree([]));

        Assert.Equal(0, result.ExitCode);
        using var json = System.Text.Json.JsonDocument.Parse(result.StdOut);
        Assert.Equal("match", json.RootElement.GetProperty("type").GetString());
        Assert.Equal("hit\n", json.RootElement.GetProperty("line").GetString());
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("a\nb\n", "-UF $'a\\nb'", "a\nb\n")]
    [InlineData("a\nb\n", "-UFo $'a\\nb'", "a\nb\n")]
    [InlineData("a\nb\n", "-UFc $'a\\nb'", "1\n")]
    [InlineData("hit hit\n", "-Uc 'hit|$'", "2\n")]
    [InlineData("hit hit\n", "-Uc '(?s:.){0,0}'", "1\n")]
    [InlineData("hit hit\n", "-Uc '(?s:.){00}'", "1\n")]
    [InlineData("éβ\n", "-co '\\b|a*'", "5\n")]
    [InlineData("éβ\n", "-Uoc 'a*|\\b'", "5\n")]
    [InlineData("éβ\n", "-co '(?<name>a*)'", "5\n")]
    [InlineData("éβ\n", "-co 'α*'", "5\n")]
    [InlineData("éβ\n", "-co '\\u03B1*'", "5\n")]
    [InlineData("aa\n", "-Uo '\\b|a*'", "\na\n")]
    [InlineData("aa\n", "-UPo '\\b|a*'", "a\n")]
    public async Task CombinesMultilineAndEmptyAlternatives(string input, string arguments, string expected)
    {
        await using var result = await EndToEndHarness.RunScriptAsync("rg " + arguments,
            EndToEndHarness.BuildTree([]), System.Text.Encoding.UTF8.GetBytes(input));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("a\n\n", "4\n")]
    [InlineData("aa\na\n\n", "3\n")]
    [InlineData("\na\n", "5\n")]
    public async Task FixedCountsPreserveEmptyPatternPriority(string patterns, string expected)
    {
        await using var result = await EndToEndHarness.RunScriptAsync("rg -Fco -f /patterns",
            EndToEndHarness.BuildTree([("/patterns", patterns)]), "aa\nb\n"u8.ToArray());

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("\n", "-UFwc ''", "1\n", 0)]
    [InlineData("\n", "-Fwco ''", "1\n", 0)]
    [InlineData(" . \n", "-UFwo ''", "\n\n\n\n", 0)]
    [InlineData(" é \n", "-Fwco ''", "2\n", 0)]
    [InlineData("a b\n", "-Fwc ''", "", 1)]
    [InlineData("a b\n", "-UFwq ''", "", 1)]
    [InlineData("b\n", "-Uo '(?:a|\\n)*'", "", 0)]
    [InlineData("aa\nbb\naa\nbb\n", "-Uo '(?:a|\\n)*'", "aa\naa\n", 0)]
    public async Task RespectsEmptyMatchConstraints(string input, string arguments, string expected, int exitCode)
    {
        await using var result = await EndToEndHarness.RunScriptAsync("rg " + arguments,
            EndToEndHarness.BuildTree([]), System.Text.Encoding.UTF8.GetBytes(input));

        Assert.Equal(exitCode, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-Fwo")]
    [InlineData("-UFwo")]
    public async Task FixedWordSearchRetainsPatternsAfterEmptyAlternative(string arguments)
    {
        await using var result = await EndToEndHarness.RunScriptAsync("rg " + arguments + " -f /patterns",
            EndToEndHarness.BuildTree([("/patterns", "\na\n")]), "a\n"u8.ToArray());

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("a\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-Fwico", "é", "É", "1\n")]
    [InlineData("-UFwico", "é", "É", "1\n")]
    [InlineData("-Fwi", "é", "É", "É\n")]
    [InlineData("-Fwio", "k", "K", "K\n")]
    [InlineData("-UFwio", "k", "K", "K\n")]
    [InlineData("-Fwico", "Σ", "ς", "1\n")]
    [InlineData("-UFwico", "Σ", "ς", "1\n")]
    [InlineData("-Fwico", "K.\nK", "K.", "1\n")]
    [InlineData("-Fwico", "K\nK.", "K.", "2\n")]
    [InlineData("-UFwico", "K.\nK", "K.", "1\n")]
    [InlineData("-UFwico", "K\nK.", "K.", "2\n")]
    public async Task EmptyWordPatternsPreserveUnicodeCaseAndPriority(
        string arguments, string patterns, string input, string expected)
    {
        await using var result = await EndToEndHarness.RunScriptAsync("rg " + arguments + " -f /patterns",
            EndToEndHarness.BuildTree([("/patterns", "\n" + patterns + "\n")]),
            System.Text.Encoding.UTF8.GetBytes(input + "\n"));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-Fwico", "x")]
    [InlineData("-UFwico", "x")]
    [InlineData("-Fwico", "Éx")]
    [InlineData("-UFwico", "xÉ")]
    [InlineData("-Fwico", "É\u200c")]
    [InlineData("-UFwico", "\u0301É")]
    public async Task EmptyWordPatternsRejectUnmatchedOrEmbeddedLiterals(string arguments, string input)
    {
        await using var result = await EndToEndHarness.RunScriptAsync("rg " + arguments + " -f /patterns",
            EndToEndHarness.BuildTree([("/patterns", "\né\n")]),
            System.Text.Encoding.UTF8.GetBytes(input + "\n"));

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-aUco")]
    [InlineData("-aUPco")]
    public async Task CountsEmptyMatchesAfterMalformedUtf8(string arguments)
    {
        byte[] input = [0x80, 0x81, (byte)'\n'];
        await using var result = await EndToEndHarness.RunScriptAsync("rg " + arguments + " '.*'",
            EndToEndHarness.BuildTree([]), input);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("3\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-aco", ".")]
    [InlineData("-aUco", ".")]
    [InlineData("-aUPco", ".")]
    [InlineData("-aUPco", "(*NO_JIT).")]
    [InlineData("-aUPco", "(?(?=é).|.)")]
    public async Task CountsNonemptyMatchesAroundMalformedUtf8(string arguments, string pattern)
    {
        byte[] input = [0xc3, 0xa9, 0xff, 0xc3, 0xa9, (byte)'\n'];
        await using var result = await EndToEndHarness.RunScriptAsync("rg " + arguments + " '" + pattern + "'",
            EndToEndHarness.BuildTree([]), input);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("2\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-Fwco")]
    [InlineData("-UFwco")]
    [InlineData("-Fwico")]
    [InlineData("-UFwico")]
    public async Task EmptyWordPatternsPreserveFixedPatternCapacity(string arguments)
    {
        var literals = Enumerable.Range(0, 500)
            .Select(index => "wörd" + index.ToString("D4") + new string('x', 40)).ToArray();
        var patterns = "\n" + string.Join('\n', literals) + "\n";
        var input = arguments.Contains('i') ? literals[^1].ToUpperInvariant() : literals[^1];
        await using var result = await EndToEndHarness.RunScriptAsync("rg " + arguments + " -f /patterns",
            EndToEndHarness.BuildTree([("/patterns", patterns)]),
            System.Text.Encoding.UTF8.GetBytes(input + "\n"));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("1\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }
}
