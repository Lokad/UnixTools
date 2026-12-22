namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class DiffModesTests
{
    [Theory]
    [InlineData("diff -T", "1c1\n<\tx\ty\n---\n>\tx\tz\n")]
    [InlineData("diff -T --initial-tab -t --tabsize=2", "1c1\n<\tx y\n---\n>\tx z\n")]
    [InlineData("diff --normal --normal --color=auto --color=never", "1c1\n< x\ty\n---\n> x\tz\n")]
    [InlineData("diff --color=never --color=auto -t --tabsize 2 --tabsize=02", "1c1\n< x y\n---\n> x z\n")]
    [InlineData("diff -Tu -L a -L b", "--- a\n+++ b\n@@ -1 +1 @@\n-\tx\ty\n+\tx\tz\n")]
    [InlineData("diff -Tc -L a -L b", "*** a\n--- b\n***************\n*** 1 ****\n!\tx\ty\n--- 1 ----\n!\tx\tz\n")]
    [InlineData("diff -y --tabsize=3 -W20", "x\ty\t\t|\tx\tz\n")]
    [InlineData("sdiff --tabsize 3 -w20 --tabsize=3", "x\ty\t\t|\tx\tz\n")]
    [InlineData("sdiff -tw20 --tabsize=3", "x  y     |  x  z\n")]
    public async Task TabStopsApplyToContentAndSideBySidePadding(string command, string expected)
    {
        var tree = EndToEndHarness.BuildTree([("/a", "x\ty\n"), ("/b", "x\tz\n")]);
        await using var result = await EndToEndHarness.RunScriptAsync($"{command} /a /b", tree);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("diff --tabsize=2 -E", "x", " ")]
    [InlineData("diff -E --tabsize=4", "界", "  ")]
    [InlineData("diff -E --tabsize=4", "é", "   ")]
    [InlineData("sdiff -sE --tabsize=2", "x", " ")]
    [InlineData("sdiff --tabsize=4 --tabsize 4 -sE", "x", "   ")]
    public async Task TabEquivalenceUsesDisplayWidths(string command, string start, string spaces)
    {
        var tree = EndToEndHarness.BuildTree([("/a", start + "\tend\n"), ("/b", start + spaces + "end\n")]);
        await using var result = await EndToEndHarness.RunScriptAsync($"{command} /a /b", tree);
        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("diff --tabsize=2 --tabsize=4", "conflicting tabsize")]
    [InlineData("diff --tabsize=4 --tabsize=2 --tabsize=4", "conflicting tabsize")]
    [InlineData("sdiff --tabsize=4 --tabsize 2", "conflicting tabsize")]
    [InlineData("diff --tabsize=0 --tabsize=2", "invalid tabsize")]
    [InlineData("sdiff --tabsize=bad --tabsize=3", "invalid tabsize")]
    [InlineData("diff --normal -u", "conflicting output")]
    [InlineData("diff -y --normal", "conflicting output")]
    [InlineData("diff --color=bad --color=auto", "unsupported color")]
    public async Task ConflictingSettingsFailBeforeOpeningOperands(string command, string diagnostic)
    {
        await using var result = await EndToEndHarness.RunScriptAsync($"{command} /a /b", EndToEndHarness.BuildTree([]));
        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Contains(diagnostic, result.StdErr);
    }

    [Theory]
    [InlineData("-ci")]
    [InlineData("-i --context=1")]
    [InlineData("-iC1 -C0")]
    [InlineData("-iC0 -C 1")]
    public async Task ContextStyleRetainsBothOriginalSpellingsAndLargestRadius(string flags)
    {
        var tree = EndToEndHarness.BuildTree([("/a", "One\na\nTwo\n"), ("/b", "one\nb\ntwo\n")]);
        await using var result = await EndToEndHarness.RunScriptAsync($"diff {flags} -Lold -Lnew /a /b", tree);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal("*** old\n--- new\n***************\n*** 1,3 ****\n  One\n! a\n  Two\n"
            + "--- 1,3 ----\n  one\n! b\n  two\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-c", "1\n2\n", "0\n1\n2\n3\n", "*** 1,2 ****\n--- 1,4 ----\n+ 0\n  1\n  2\n+ 3\n")]
    [InlineData("-C0", "1\n2\n", "0\n1\n2\n3\n", "*** 0 ****\n--- 1 ----\n+ 0\n***************\n*** 2 ****\n--- 4 ----\n+ 3\n")]
    [InlineData("--context", "1\n2\n", "", "*** 1,2 ****\n- 1\n- 2\n--- 0 ----\n")]
    [InlineData("-C0", "a", "b\n", "*** 1 ****\n! a\n\\ No newline at end of file\n--- 1 ----\n! b\n")]
    public async Task ContextHeadersAndEmptySides(string flags, string left, string right, string body)
    {
        var tree = EndToEndHarness.BuildTree([("/a", left), ("/b", right)]);
        await using var result = await EndToEndHarness.RunScriptAsync($"diff {flags} -Lold -Lnew /a /b", tree);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal("*** old\n--- new\n***************\n" + body, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-y -W30", "one\t\tone\nx\t      |\ty\na\tb     |\ta\tc\n")]
    [InlineData("-yyW30 --width 030 --suppress-common-lines", "x\t      |\ty\na\tb     |\ta\tc\n")]
    [InlineData("--side-by-side --width=30 --left-column", "one\t      (\nx\t      |\ty\na\tb     |\ta\tc\n")]
    [InlineData("-ytW30", "one              one\nx             |  y\na       b     |  a       c\n")]
    [InlineData("-t", "2,3c2,3\n< x\n< a       b\n---\n> y\n> a       c\n")]
    [InlineData("-qy", "Files /a and /b differ\n")]
    public async Task SideBySideUsesDiffOptionSpellings(string options, string expected)
    {
        var tree = EndToEndHarness.BuildTree([("/a", "one\nx\na\tb\n"), ("/b", "one\ny\na\tc\n")]);
        await using var result = await EndToEndHarness.RunScriptAsync($"diff {options} /a /b", tree);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task EqualSideBySideRowsPrecedeTheLabelledSummary()
    {
        var tree = EndToEndHarness.BuildTree([("/a", "x\n"), ("/b", "X\n")]);
        await using var result = await EndToEndHarness.RunScriptAsync("diff -ysiW30 -Lold -Lnew /a /b", tree);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("x\t\tX\nFiles old and new are identical\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-cu", "conflicting output style")]
    [InlineData("-U1 -C3", "conflicting output style")]
    [InlineData("-yc", "conflicting output style")]
    [InlineData("-Cbad -C0", "invalid context length")]
    [InlineData("-yu", "conflicting output style")]
    [InlineData("-U0 -y", "conflicting output style")]
    [InlineData("-yW30 -W20", "conflicting width")]
    [InlineData("-y --width=0", "invalid width")]
    public async Task InvalidSideBySideOptionsFailBeforeReadingInputs(string options, string reason)
    {
        var tree = EndToEndHarness.BuildTree([]);
        await using var result = await EndToEndHarness.RunScriptAsync($"diff {options} /a /b", tree);
        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Contains(reason, result.StdErr);
    }

    [Theory]
    [InlineData("-I '^a' -I '^b'", 0, "")]
    [InlineData("-I'^b' --ignore-matching-lines='^a'", 0, "")]
    [InlineData("-I '^a' -I '^a'", 1, "1c1\n< a\n---\n> b\n")]
    [InlineData("-I '^b'", 1, "1c1\n< a\n---\n> b\n")]
    [InlineData("-qI '^a' -I '^b' -s", 0, "Files /a and /b are identical\n")]
    [InlineData("-uI '^a' -I '^b'", 0, "")]
    [InlineData("-iI '^A' -I '^B' -q", 1, "Files /a and /b differ\n")]
    public async Task RepeatedPatternsCoverTheEntireChange(string options, int code, string expected)
    {
        var tree = EndToEndHarness.BuildTree([("/a", "a\n"), ("/b", "b\n")]);
        await using var result = await EndToEndHarness.RunScriptAsync($"diff {options} /a /b", tree);
        Assert.Equal(code, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-B -I '^x'", "3,4c3\n< x\n< old\n---\n> new\n")]
    [InlineData("-I '^x'", "1c1\n< \n---\n> x1\n3,4c3\n< x\n< old\n---\n> new\n")]
    public async Task MixedChangeIsKeptIntactAndIndependentFromEarlierChange(string options, string expected)
    {
        var tree = EndToEndHarness.BuildTree([("/a", "\nsame\nx\nold\n"), ("/b", "x1\nsame\nnew\n")]);
        await using var result = await EndToEndHarness.RunScriptAsync($"diff {options} /a /b", tree);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task MalformedLaterPatternFailsBeforeReadingOperands()
    {
        var tree = EndToEndHarness.BuildTree([]);
        await using var result = await EndToEndHarness.RunScriptAsync("diff -I a -I '[' /a /b", tree);
        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Equal("diff: '[': Invalid regular expression\n", result.StdErr);
    }

    [Theory]
    [InlineData("-EE", "a\tb\n", "a       b\n", 0)]
    [InlineData("--ignore-tab-expansion", "a\tb", "a       b\n", 1)]
    [InlineData("-E", "a\tb\n", "a      b\n", 1)]
    [InlineData("-EZ", "a\tb\n", "a       b\n", 1)]
    [InlineData("-E", "a\tb\tc\n", "a       b       c\n", 0)]
    public async Task IgnoreTabExpansionUsesEightColumnStops(string flags, string left, string right, int status)
    {
        var tree = EndToEndHarness.BuildTree([("/a", left), ("/b", right)]);
        await using var result = await EndToEndHarness.RunScriptAsync($"diff -q {flags} /a /b", tree);
        Assert.Equal(status, result.ExitCode);
        Assert.Equal(status == 1 ? "Files /a and /b differ\n" : "", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("", 1, "Binary files /a and /b differ\n")]
    [InlineData("-ii -Lold -Lnew", 1, "Binary files old and new differ\n")]
    [InlineData("-qi", 1, "Files /a and /b differ\n")]
    [InlineData("-aa", 1, "1c1\n< a\0\n---\n> A\0\n")]
    [InlineData("--text -is", 0, "Files /a and /b are identical\n")]
    [InlineData("-aiq -ss -Lbefore -Lafter", 0, "Files before and after are identical\n")]
    public async Task BinaryClassificationPrecedesComparisonOptions(string options, int code, string output)
    {
        var tree = EndToEndHarness.BuildTree([("/a", "a\0\n"), ("/b", "A\0\n")]);
        await using var result = await EndToEndHarness.RunScriptAsync($"diff {options} /a /b", tree);

        Assert.Equal(code, result.ExitCode);
        Assert.Equal(output, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData(4095, "Binary files /a and - differ\n")]
    [InlineData(4096, "1c1\n< a\n---\n> b\n")]
    public async Task BinaryDetectionSamplesInitialBlockOnEitherInput(int offset, string output)
    {
        var suffix = new string('x', offset - 2) + "\0\n";
        var tree = EndToEndHarness.BuildTree([("/a", "a\n" + suffix)]);
        await using var result = await EndToEndHarness.RunScriptAsync("diff /a -", tree, System.Text.Encoding.UTF8.GetBytes("b\n" + suffix));

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(output, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-B", "a\n\nb\n", "a\nb\n", 0, "")]
    [InlineData("-qBs", "a\n\nb\n", "a\nb\n", 0, "Files /a and /b are identical\n")]
    [InlineData("-iwBB", "ÉtÉ\n \t\nb\n", "été\nB\n", 0, "")]
    [InlineData("-B", "a\n \nb\n", "a\nb\n", 1, "2d1\n<  \n")]
    [InlineData("-B", "a\n\nx\n", "a\ny\n", 1, "2,3c2\n< \n< x\n---\n> y\n")]
    [InlineData("-qB", "a\n\nx\n", "a\ny\n", 1, "Files /a and /b differ\n")]
    [InlineData("-B", "a\n\nb\nc\nd\ne\n", "a\nb\nc\nd\nf\n", 1, "6c5\n< e\n---\n> f\n")]
    [InlineData("-B -L/a -L/b -U1", "a\n\nb\nc\nd\ne\n", "a\nb\nc\nd\nf\n", 1, "--- /a\n+++ /b\n@@ -5,2 +4,2 @@\n d\n-e\n+f\n")]
    [InlineData("-B -L/a -L/b -U2", "a\n\nb\nc\nd\ne\n", "a\nb\nc\nd\nf\n", 1, "--- /a\n+++ /b\n@@ -1,6 +1,5 @@\n a\n-\n b\n c\n d\n-e\n+f\n")]
    [InlineData("--ignore-case", "x\nÉté\nz\n", "y\nété\nw\n", 1, "1c1\n< x\n---\n> y\n3c3\n< z\n---\n> w\n")]
    public async Task ComparisonKeepsOriginalLineNumbersAndOnlySkipsEntireBlankChanges(
        string options, string left, string right, int code, string output)
    {
        var tree = EndToEndHarness.BuildTree([("/a", left), ("/b", right)]);
        await using var result = await EndToEndHarness.RunScriptAsync($"diff {options} /a /b", tree);

        Assert.Equal(code, result.ExitCode);
        Assert.Equal(output, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task ReportIdenticalWorksWithSharedStdin()
    {
        await using var result = await EndToEndHarness.RunScriptAsync("diff --report-identical-files - -", EndToEndHarness.BuildTree([]));
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("Files - and - are identical\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }
}
