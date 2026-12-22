namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class TextRelationToolsTestsEndToEnd
{
    [Fact]
    public async Task Diff_DefaultReportsChangedLineRanges()
    {
        await using var result = await RunAsync("diff /old /new");

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("2c2,3\n< b\n---\n> c\n> d\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Diff_UnifiedIncludesContextAndHeaders()
    {
        await using var result = await RunAsync("diff -u -L/old -L/new /old /new");

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(
            "--- /old\n+++ /new\n@@ -1,2 +1,3 @@\n a\n-b\n+c\n+d\n",
            result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Theory]
    [InlineData("-U0")]
    [InlineData("-U 0")]
    [InlineData("--unified=0")]
    public async Task Diff_ZeroContextOmitsEqualLines(string options)
    {
        var tree = EndToEndHarness.BuildTree([
            ("/left", "first\nold\nlast\n"),
            ("/right", "first\nnew\nlast\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync($"diff {options} -L/left -L/right /left /right", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("--- /left\n+++ /right\n@@ -2 +2 @@\n-old\n+new\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-U1 -U0", "@@ -4,3 +4,3 @@\n d\n-old\n+new\n e\n")]
    [InlineData("-U0 --unified=1", "@@ -4,3 +4,3 @@\n d\n-old\n+new\n e\n")]
    [InlineData("-u -U0", "@@ -2,7 +2,7 @@\n b\n c\n d\n-old\n+new\n e\n f\n g\n")]
    [InlineData("-U0 -u", "@@ -2,7 +2,7 @@\n b\n c\n d\n-old\n+new\n e\n f\n g\n")]
    [InlineData("-U1", "@@ -4,3 +4,3 @@\n d\n-old\n+new\n e\n")]
    [InlineData("-U 1", "@@ -4,3 +4,3 @@\n d\n-old\n+new\n e\n")]
    [InlineData("-u", "@@ -2,7 +2,7 @@\n b\n c\n d\n-old\n+new\n e\n f\n g\n")]
    [InlineData("--unified", "@@ -2,7 +2,7 @@\n b\n c\n d\n-old\n+new\n e\n f\n g\n")]
    [InlineData("-U2147483647", "@@ -1,9 +1,9 @@\n a\n b\n c\n d\n-old\n+new\n e\n f\n g\n h\n")]
    public async Task Diff_ContextCountAppliesBeforeAndAfterChanges(string options, string hunk)
    {
        var tree = EndToEndHarness.BuildTree([
            ("/left", "a\nb\nc\nd\nold\ne\nf\ng\nh\n"),
            ("/right", "a\nb\nc\nd\nnew\ne\nf\ng\nh\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync($"diff {options} -L/left -L/right /left /right", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("--- /left\n+++ /right\n" + hunk, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("", "new\n", "@@ -0,0 +1 @@\n+new\n")]
    [InlineData("old\n", "", "@@ -1 +0,0 @@\n-old\n")]
    [InlineData("same\n", "same\nnew\n", "@@ -1,0 +2 @@\n+new\n")]
    [InlineData("same\nold\n", "same\n", "@@ -2 +1,0 @@\n-old\n")]
    public async Task Diff_ZeroContextReportsEmptyRanges(string original, string current, string hunk)
    {
        var tree = EndToEndHarness.BuildTree([("/left", original), ("/right", current)]);

        await using var result = await EndToEndHarness.RunScriptAsync("diff -U0 -L/left -L/right /left /right", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("--- /left\n+++ /right\n" + hunk, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-U0", "@@ -2 +2,2 @@\n-b\n+c\n+d\n")]
    [InlineData("-U1", "@@ -1,2 +1,3 @@\n a\n-b\n+c\n+d\n")]
    public async Task Diff_ContextCountReadsStandardInput(string option, string hunk)
    {
        await using var result = await RunAsync($"cat /old | diff {option} -L- -L/new - /new");

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("--- -\n+++ /new\n" + hunk, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-U")]
    [InlineData("-U nope")]
    [InlineData("-U-1")]
    [InlineData("-U-1 -U0")]
    [InlineData("--unified=bad -U0")]
    [InlineData("-U=-1")]
    [InlineData("-U 1.5")]
    [InlineData("-U2147483648")]
    public async Task Diff_InvalidContextCountReportsTrouble(string options)
    {
        await using var result = await RunAsync($"diff {options} /old /new");

        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.StartsWith("diff: ", result.StdErr);
    }

    [Theory]
    [InlineData("-q")]
    [InlineData("-q -U0")]
    public async Task Diff_BriefReportsOnlyThatFilesDiffer(string options)
    {
        await using var result = await RunAsync($"diff {options} /old /new");

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("Files /old and /new differ\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-U0")]
    [InlineData("-U2147483647")]
    public async Task Diff_EqualFilesExitSuccessfullyWithoutOutput(string options)
    {
        await using var result = await RunAsync($"diff {options} /old /same");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-U2100")]
    [InlineData("-U2147483647")]
    public async Task Diff_LargeEqualFilesRemainEqualBeyondMatrixLimit(string option)
    {
        var content = string.Concat(Enumerable.Repeat("x\n", 2_100));
        var tree = EndToEndHarness.BuildTree([("/left", content), ("/right", content)]);

        await using var result = await EndToEndHarness.RunScriptAsync($"diff {option} /left /right", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Theory]
    [InlineData(2_100)]
    [InlineData(10_000)]
    public async Task Diff_LargeContextRetainsShortLinesBeforeAChange(int prefixCount)
    {
        const int contextCount = 2_100;
        var lines = Enumerable.Range(0, prefixCount).Select(index => $"line-{index}\n").ToArray();
        var prefix = string.Concat(lines);
        var tree = EndToEndHarness.BuildTree([
            ("/left", prefix + "old\n"),
            ("/right", prefix + "new\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("diff -U2100 -L/left -L/right /left /right", tree);

        var start = prefixCount - contextCount + 1;
        var expectedContext = string.Concat(lines.TakeLast(contextCount).Select(line => " " + line));
        Assert.Equal(1, result.ExitCode);
        Assert.Equal(
            $"--- /left\n+++ /right\n@@ -{start},2101 +{start},2101 @@\n" + expectedContext + "-old\n+new\n",
            result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-u", 1)]
    [InlineData("-U3", 1)]
    [InlineData("-U2", 2)]
    [InlineData("-U0", 2)]
    public async Task Diff_UnifiedMergesOnlyOverlappingContextRanges(string option, int hunkCount)
    {
        var original = "one\nold-a\nc1\nc2\nc3\nc4\nc5\nold-b\nend\n";
        var current = "one\nnew-a\nc1\nc2\nc3\nc4\nc5\nnew-b\nend\n";
        var tree = EndToEndHarness.BuildTree([("/left", original), ("/right", current)]);

        await using var result = await EndToEndHarness.RunScriptAsync($"diff {option} /left /right", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(hunkCount, result.StdOut.Split('\n').Count(line => line.StartsWith("@@ ")));
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Diff_UnifiedComposesWithPipelineConsumers()
    {
        await using var result = await RunAsync("diff -u -L/old -L/new /old /new | head -n 4");

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("--- /old\n+++ /new\n@@ -1,2 +1,3 @@\n a\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Diff_MarksMissingFinalNewlines()
    {
        var tree = EndToEndHarness.BuildTree([("/left", "a"), ("/right", "b")]);

        await using var result = await EndToEndHarness.RunScriptAsync("diff /left /right", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(
            "1c1\n< a\n\\ No newline at end of file\n---\n> b\n\\ No newline at end of file\n",
            result.StdOut);
    }

    [Fact]
    public async Task Paste_DefaultMergesCorrespondingLines()
    {
        await using var result = await RunAsync("paste /columns-left /columns-right");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("a\t1\nb\t2\n\t3\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Paste_SerialCyclesCustomDelimiters()
    {
        await using var result = await RunAsync("paste -s -d',;' /three-lines");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("a,b;c\n", result.StdOut);
    }

    [Fact]
    public async Task Paste_ReadsExplicitStandardInput()
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "paste - /columns-right",
            BuildTree(),
            "x\ny\n"u8.ToArray());

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("x\t1\ny\t2\n\t3\n", result.StdOut);
    }

    [Theory]
    [InlineData("cmp")]
    [InlineData("diff")]
    public async Task ComparisonWithStandardInputTwiceRecognizesTheSameDescriptor(string command)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            $"{command} - -",
            BuildTree(),
            "a\nb\n"u8.ToArray());

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Comm_DefaultEmitsThreeColumns()
    {
        await using var result = await RunAsync("comm /set-left /set-right");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("a\n\t\tb\n\tc\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Comm_SuppressionFlagsCompose()
    {
        await using var result = await RunAsync("comm -12 /set-left /set-right");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("b\n", result.StdOut);
    }

    [Fact]
    public async Task Comm_PreservesCarriageReturnsAsInputData()
    {
        var tree = EndToEndHarness.BuildTree([("/left", "a\r\n"), ("/right", "a\r\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("comm -12 /left /right", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("a\r\n", result.StdOut);
    }

    [Fact]
    public async Task Join_DefaultJoinsOnFirstBlankSeparatedField()
    {
        await using var result = await RunAsync("join /join-space-left /join-space-right");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("b left right\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Theory]
    [InlineData("join -t, -1 1 -2 1 -o 0,1.2,2.2 -a 1 -a 2 /join-left /join-right")]
    [InlineData("join -t, -11 -21 -o0,1.2,2.2 -a1 -a2 /join-left /join-right")]
    public async Task Join_SupportsKeysProjectionAndUnpairedRows(string script)
    {
        await using var result = await RunAsync(script);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
            "a,x,\nb,y,z\nb,y,z2\nb,y2,z\nb,y2,z2\nc,,w\n",
            result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Join_CachesCompactRepeatedProjectionsForDuplicateGroups()
    {
        await using var result = await RunAsync(
            "join -t, -o 2.3,1.2,1.2,0,2.2,2.2 /join-left /join-right");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
            ",y,y,b,z,z\n,y,y,b,z2,z2\n,y2,y2,b,z,z\n,y2,y2,b,z2,z2\n",
            result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Cmp_ReportsFirstDifferingByteAndLine()
    {
        await using var result = await RunAsync("cmp /old /new");

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("/old /new differ: byte 3, line 2\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Cmp_SilentSuppressesDifferenceOutput()
    {
        await using var result = await RunAsync("cmp -s /old /new");

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Cmp_EqualFilesExitSuccessfully()
    {
        await using var result = await RunAsync("cmp /old /same");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
    }

    [Fact]
    public async Task Cmp_ReportsEndOfShorterInputOnStandardError()
    {
        var tree = EndToEndHarness.BuildTree([("/short", "a"), ("/long", "ab")]);

        await using var result = await EndToEndHarness.RunScriptAsync("cmp /short /long", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal("cmp: EOF on /short after byte 1, in line 1\n", result.StdErr);
    }

    [Fact]
    public async Task Cmp_SilentSuppressesOpenErrors()
    {
        await using var result = await RunAsync("cmp -s /missing /same");

        Assert.Equal(2, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Sdiff_FormatsCommonChangedAndInsertedRows()
    {
        await using var result = await RunAsync("sdiff /old /new");

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("a" + new string('\t', 8) + "a\n" +
            "b" + new string('\t', 7) + "      |\tc\n" +
            new string('\t', 7) + "      >\td\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Sdiff_EqualFilesRenderSideBySideAndExitSuccessfully()
    {
        await using var result = await RunAsync("sdiff /old /same");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
            "a" + new string('\t', 8) + "a\n" +
            "b" + new string('\t', 8) + "b\n",
            result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Sdiff_WithStandardInputTwiceReadsAndRendersItOnce()
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "sdiff - -",
            BuildTree(),
            "a\nb\n"u8.ToArray());

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
            "a" + new string('\t', 8) + "a\n" +
            "b" + new string('\t', 8) + "b\n",
            result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Sdiff_PreservesMissingFinalNewlineForRepeatedStandardInput()
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "sdiff - -",
            BuildTree(),
            "a"u8.ToArray());

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("a" + new string('\t', 8) + "a", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Theory]
    [InlineData("a\n", "a", '/')]
    [InlineData("a", "a\n", '\\')]
    [InlineData("a", "b", '|')]
    public async Task Sdiff_UsesFinalNewlineMarkersAndPreservesOutputTermination(
        string left,
        string right,
        char marker)
    {
        var tree = EndToEndHarness.BuildTree([("/left", left), ("/right", right)]);

        await using var result = await EndToEndHarness.RunScriptAsync("sdiff /left /right", tree);

        var leftColumn = left.TrimEnd('\n');
        var rightColumn = right.TrimEnd('\n');
        var terminator = left.EndsWith('\n') || right.EndsWith('\n') ? "\n" : string.Empty;
        Assert.Equal(1, result.ExitCode);
        Assert.Equal(
            leftColumn + new string('\t', 7) + "      " + marker + "\t" + rightColumn + terminator,
            result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Sdiff_TruncatesBothColumnsToDefaultWidth()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/left", new string('l', 80) + "\n"),
            ("/right", new string('r', 80) + "\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("sdiff /left /right", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(new string('l', 61) + " |\t" + new string('r', 61) + "\n", result.StdOut);
    }

    [Fact]
    public async Task Sdiff_TruncatesAtUtf8RuneBoundaries()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/left", new string('a', 60) + "éx\n"),
            ("/right", new string('b', 60) + "öy\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("sdiff /left /right", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(
            new string('a', 60) + "é |\t" + new string('b', 60) + "ö\n",
            result.StdOut);
        Assert.DoesNotContain('\uFFFD', result.StdOut);
    }

    [Fact]
    public async Task Sdiff_UsesTerminalWidthsForWideAndCombiningRunes()
    {
        var left = new string('界', 30) + "e\u0301x\n";
        var right = new string('語', 30) + "o\u0308y\n";
        var tree = EndToEndHarness.BuildTree([("/left", left), ("/right", right)]);

        await using var result = await EndToEndHarness.RunScriptAsync("sdiff /left /right", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(
            new string('界', 30) + "e\u0301 |\t" + new string('語', 30) + "o\u0308\n",
            result.StdOut);
    }

    [Fact]
    public async Task Sdiff_MeasuresRightTabsFromTheirTerminalColumn()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/left", "x\n"),
            ("/right", "\t" + new string('r', 57) + "tail\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("sdiff /left /right", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("x" + new string('\t', 7) + "      |\t\t" + new string('r', 53) + "\n", result.StdOut);
    }

    [Fact]
    public async Task MissingInputUsesConventionalDiagnosticWithoutRuntimeDetails()
    {
        await using var result = await RunAsync("diff /missing /new");

        Assert.Equal(2, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal("diff: /missing: No such file or directory\n", result.StdErr);
    }

    [Theory]
    [InlineData("diff")]
    [InlineData("paste")]
    [InlineData("comm")]
    [InlineData("join")]
    [InlineData("cmp")]
    [InlineData("sdiff")]
    public async Task TextRelationToolsExposeDiscoverableHelp(string command)
    {
        await using var result = await RunAsync(command + " --help");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Usage: " + command, result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    private static Task<EndToEndHarness.ExecutionResult> RunAsync(string script) =>
        EndToEndHarness.RunScriptAsync(script, BuildTree());

    private static IFileTreeSource BuildTree() =>
        EndToEndHarness.BuildTree([
            ("/old", "a\nb\n"),
            ("/same", "a\nb\n"),
            ("/new", "a\nc\nd\n"),
            ("/columns-left", "a\nb\n"),
            ("/columns-right", "1\n2\n3\n"),
            ("/three-lines", "a\nb\nc\n"),
            ("/set-left", "a\nb\n"),
            ("/set-right", "b\nc\n"),
            ("/join-space-left", "a unused\nb left\n"),
            ("/join-space-right", "b right\nc unused\n"),
            ("/join-left", "a,x\nb,y\nb,y2\n"),
            ("/join-right", "b,z\nb,z2\nc,w\n")
        ]);
}
