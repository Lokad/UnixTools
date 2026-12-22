namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class DiffLabelTestsEndToEnd
{
    [Theory]
    [InlineData("-u --label 'a/Source file.txt' --label 'b/Source file.txt'", "a/Source file.txt", "b/Source file.txt")]
    [InlineData("-u -Lbefore -Lafter", "before", "after")]
    [InlineData("-u --label=before --label=after", "before", "after")]
    [InlineData("-u -L before --label after", "before", "after")]
    [InlineData("-u -Lbefore", "before", "/right\t1970-01-01 00:00:00.000000000 +0000")]
    [InlineData("-u --label='' --label=''", "", "")]
    [InlineData("-u --label='-old' --label='雪 after'", "-old", "雪 after")]
    [InlineData("-u --label -old --label after", "-old", "after")]
    [InlineData("-u -L -old -L after", "-old", "after")]
    [InlineData("-u -Lu -Lafter", "u", "after")]
    [InlineData("-u -Lqb -Lafter", "qb", "after")]
    [InlineData("-uLbefore -Lafter", "before", "after")]
    [InlineData("-uL --before -Lafter", "--before", "after")]
    [InlineData("-u --label -- -Lafter", "--", "after")]
    [InlineData("-u -L=before -Lafter", "=before", "after")]
    [InlineData("-unified -label before -label=after", "before", "after")]
    [InlineData("-u -L -unified -Lafter", "-unified", "after")]
    [InlineData("-u --label==before --label=after", "=before", "after")]
    public async Task UnifiedHeadersUseLabelsInInputOrder(string options, string leftName, string rightName)
    {
        var tree = EndToEndHarness.BuildTree([], [("/left", "old\n", DateTimeOffset.UnixEpoch), ("/right", "new\n", DateTimeOffset.UnixEpoch)]);

        await using var result = await EndToEndHarness.RunScriptAsync($"diff {options} /left /right", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal($"--- {leftName}\n+++ {rightName}\n@@ -1 +1 @@\n-old\n+new\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("- /right", "old\n")]
    [InlineData("/left -", "new\n")]
    public async Task LabelsApplyToEitherStandardInputOperand(string operands, string input)
    {
        var tree = EndToEndHarness.BuildTree([("/left", "old\n"), ("/right", "new\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync(
            $"diff -U0 -Lbefore -Lafter {operands}", tree, System.Text.Encoding.UTF8.GetBytes(input));

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("--- before\n+++ after\n@@ -1 +1 @@\n-old\n+new\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-q", "Files before and after differ\n")]
    [InlineData("-qb", "Files before and after differ\n")]
    [InlineData("", "1c1\n< old\n---\n> new\n")]
    public async Task LabelsRespectTheSelectedOutputFormat(string format, string expectedOutput)
    {
        var tree = EndToEndHarness.BuildTree([("/left", "old\n"), ("/right", "new\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync($"diff {format} -Lbefore -Lafter /left /right", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(expectedOutput, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-u", "same\n")]
    [InlineData("-q", "same\n")]
    [InlineData("-uw", "s a m e\n")]
    public async Task LabelsDoNotMakeEqualInputsDiffer(string options, string right)
    {
        var tree = EndToEndHarness.BuildTree([("/left", "same\n"), ("/right", right)]);

        await using var result = await EndToEndHarness.RunScriptAsync($"diff {options} -Lbefore -Lafter /left /right", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-Uu 0", "-u -U0")]
    [InlineData("-Uq 0", "-q -U0")]
    [InlineData("-Ub 0", "-b -U0")]
    [InlineData("-Uw 0", "-w -U0")]
    [InlineData("-UZ 0", "-Z -U0")]
    [InlineData("-uUq 0", "-u -q -U0")]
    [InlineData("-uU 1", "-u -U1")]
    [InlineData("-qU 0", "-q -U0")]
    [InlineData("-U -- 0", "-U0")]
    [InlineData("-unified", "--unified")]
    [InlineData("-brief", "--brief")]
    [InlineData("-ignore-space-change", "--ignore-space-change")]
    [InlineData("-ignore-all-space", "--ignore-all-space")]
    [InlineData("-ignore-trailing-space", "--ignore-trailing-space")]
    [InlineData("-strip-trailing-cr", "--strip-trailing-cr")]
    public async Task ExistingComparisonOptionSpellingsKeepTheirBehavior(string options, string equivalent)
    {
        var tree = EndToEndHarness.BuildTree([
            ("/left", "first\nsame\nold\nsame\nlast\n"),
            ("/right", "first\nsame\nnew \r\nsame\nlast\n")
        ]);

        foreach (var labels in new[] { "", "-Lbefore -Lafter" })
        {
            await using var expected = await EndToEndHarness.RunScriptAsync($"diff {labels} {equivalent} /left /right", tree);
            await using var actual = await EndToEndHarness.RunScriptAsync($"diff {labels} {options} /left /right", tree);

            Assert.Equal(1, expected.ExitCode);
            Assert.Equal(expected.ExitCode, actual.ExitCode);
            Assert.Equal(expected.StdOut, actual.StdOut);
            Assert.Empty(actual.StdErr);
        }
    }

    [Theory]
    [InlineData("-U -q 0")]
    [InlineData("-Uq -b 0")]
    public async Task ContextOptionsDoNotTakeValuesFromOtherOptionGroups(string options)
    {
        var tree = EndToEndHarness.BuildTree([("/left", "old\n"), ("/right", "new\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync($"diff -Lbefore -Lafter {options} /left /right", tree);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("expects a value", result.StdErr);
        Assert.Empty(result.StdOut);
    }

    [Theory]
    [InlineData("diff /left /right -L", "expects a value")]
    [InlineData("diff /left /right --label", "expects a value")]
    [InlineData("diff -Lone --label two -Lthree /left /right", "too many file label options")]
    public async Task InvalidLabelsReportUsageErrors(string command, string diagnostic)
    {
        var tree = EndToEndHarness.BuildTree([("/left", "old\n"), ("/right", "new\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync(command, tree);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains(diagnostic, result.StdErr);
        Assert.Empty(result.StdOut);
    }

    [Fact]
    public async Task LabelsDoNotReplaceFilePathsInReadErrors()
    {
        var tree = EndToEndHarness.BuildTree([("/right", "new\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("diff -u -Lbefore -Lafter /missing /right", tree);

        Assert.Equal(2, result.ExitCode);
        Assert.Contains("/missing", result.StdErr);
        Assert.DoesNotContain("before", result.StdErr);
        Assert.Empty(result.StdOut);
    }

    [Theory]
    [InlineData("-L", "--label")]
    [InlineData("-unified", "-brief")]
    public async Task OptionLikeFilenamesRemainLiteralAfterTheTerminator(string left, string right)
    {
        var tree = EndToEndHarness.BuildTree([($"/{left}", "old\n"), ($"/{right}", "new\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync($"diff -u -Lbefore -Lafter -- {left} {right}", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("--- before\n+++ after\n@@ -1 +1 @@\n-old\n+new\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }
}
