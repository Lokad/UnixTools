namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class DiffWhitespaceTestsEndToEnd
{
    [Theory]
    [InlineData("", "a\r\n", "a\n", 1)]
    [InlineData("--strip-trailing-cr", "a\r\n", "a\n", 0)]
    [InlineData("--strip-trailing-cr", "a\r", "a", 1)]
    [InlineData("--strip-trailing-cr", "a\r\r\n", "a\r\n", 1)]
    [InlineData("--strip-trailing-cr", "a\rb\n", "ab\n", 1)]
    [InlineData("-Z", "a \t\r\v\f\n", "a\n", 0)]
    [InlineData("--ignore-trailing-space", "a\tb \n", "a b\n", 1)]
    [InlineData("-b", " a\t \vb \f\r\n", "\ta b\n", 0)]
    [InlineData("--ignore-space-change", "ab\n", "a b\n", 1)]
    [InlineData("-b", "a\n", " a\n", 1)]
    [InlineData("-w", " a\t\rb\v\f \n", "ab\n", 0)]
    [InlineData("--ignore-all-space", "ab\n", "a\nb\n", 1)]
    [InlineData("-w", "", " \n", 1)]
    [InlineData("-w", "a\u00a0b\n", "ab\n", 1)]
    [InlineData("-Zb", "a\tb\n", "a  b \n", 0)]
    [InlineData("-bZ", "ab\n", "a b\n", 1)]
    [InlineData("-bwZ", "a b\n", "ab\n", 0)]
    [InlineData("-wZb", " a b \n", "ab\n", 0)]
    [InlineData("--strip-trailing-cr -b", "a\tb\r\n", "a b\n", 0)]
    [InlineData("--strip-trailing-cr -Z", "a\tb\r\n", "a b\n", 1)]
    [InlineData("", "a", "a\n", 1)]
    [InlineData("--strip-trailing-cr", "a", "a\n", 1)]
    [InlineData("-b", "a", "a\n", 0)]
    [InlineData("-w", "a \r", "a\n", 0)]
    [InlineData("-Z", "a \t", "a\n", 0)]
    public async Task ComparisonOptionsApplyToEveryOutputFormat(
        string options, string left, string right, int expectedExitCode)
    {
        var tree = EndToEndHarness.BuildTree([("/left", left), ("/right", right)]);
        foreach (var format in new[] { "", "-u", "-q", "-q -U0" })
        {
            await using var result = await EndToEndHarness.RunScriptAsync($"diff {format} {options} /left /right", tree);

            Assert.Equal(expectedExitCode, result.ExitCode);
            Assert.Empty(result.StdErr);
            if (expectedExitCode == 0)
                Assert.Empty(result.StdOut);
            else if (format.StartsWith("-q"))
                Assert.Equal("Files /left and /right differ\n", result.StdOut);
            else
                Assert.NotEmpty(result.StdOut);
        }
    }

    [Theory]
    [InlineData("--strip-trailing-cr", "a\r\n", "a\n", 0)]
    [InlineData("--ignore-space-change", "a\tb\n", "a b\n", 0)]
    [InlineData("--ignore-all-space", "a b\n", "ab\n", 0)]
    [InlineData("--ignore-trailing-space", "a \t\n", "a\n", 0)]
    [InlineData("-bwZ --strip-trailing-cr", " a b\r\n", "ab\n", 0)]
    [InlineData("-Z --strip-trailing-cr", "a\tb\r\n", "a b\n", 1)]
    public async Task ComparisonOptionsApplyToEitherStandardInputOperand(
        string options, string left, string right, int expectedExitCode)
    {
        var tree = EndToEndHarness.BuildTree([("/left", left), ("/right", right)]);
        foreach (var format in new[] { "", "-u", "-q" })
        foreach (var operands in new[] { "- /right", "/left -" })
        {
            var input = operands.StartsWith('-') ? left : right;
            await using var result = await EndToEndHarness.RunScriptAsync(
                $"diff {format} {options} {operands}", tree, System.Text.Encoding.UTF8.GetBytes(input));

            Assert.Equal(expectedExitCode, result.ExitCode);
            Assert.Empty(result.StdErr);
            if (expectedExitCode == 0)
                Assert.Empty(result.StdOut);
            else
                Assert.NotEmpty(result.StdOut);
        }
    }

    [Theory]
    [InlineData("", "1c1\n< old\r\n---\n> new\n")]
    [InlineData("-u", "--- /left\n+++ /right\n@@ -1 +1 @@\n-old\r\n+new\n")]
    [InlineData("--strip-trailing-cr", "1c1\n< old\n---\n> new\n")]
    [InlineData("-u --strip-trailing-cr", "--- /left\n+++ /right\n@@ -1 +1 @@\n-old\n+new\n")]
    public async Task StripTrailingCrAppliesToDisplayedChanges(string options, string expectedOutput)
    {
        var tree = EndToEndHarness.BuildTree([("/left", "old\r\n"), ("/right", "new\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync($"diff {options} -L/left -L/right /left /right", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(expectedOutput, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-b", "same\t line", "same  line ")]
    [InlineData("-w", "same\t line", "sa meli ne ")]
    [InlineData("-Z", "same\t line", "same\t line ")]
    [InlineData("--strip-trailing-cr -bwZ", "same\t line", "sameline \r")]
    public async Task IgnoredWhitespacePreservesSourceBytesAndNewlineDiagnostics(
        string options, string leftMiddle, string rightMiddle)
    {
        var tree = EndToEndHarness.BuildTree([
            ("/left", $"same  \nold \t\n{leftMiddle}\nend-old \r"),
            ("/right", $"same\nnew\n{rightMiddle}\nend-new\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync($"diff -u {options} -L/left -L/right /left /right", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(
            $"--- /left\n+++ /right\n@@ -1,4 +1,4 @@\n same  \n-old \t\n+new\n {leftMiddle}\n" +
            "-end-old \r\n\\ No newline at end of file\n+end-new\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task StripTrailingCrAppliesToContextAndPreservesUnterminatedCr()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/left", "same\r\nold\r\nend\r"),
            ("/right", "same\nnew\nend\r")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("diff -u --strip-trailing-cr -L/left -L/right /left /right", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(
            "--- /left\n+++ /right\n@@ -1,3 +1,3 @@\n same\n-old\n+new\n end\r\n" +
            "\\ No newline at end of file\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task StripTrailingCrMatchesLinesBetweenSeparateChanges()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/left", "old-a\r\nsame\r\nold-b\r\n"),
            ("/right", "new-a\nsame\nnew-b\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("diff -U0 --strip-trailing-cr -L/left -L/right /left /right", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(
            "--- /left\n+++ /right\n@@ -1 +1 @@\n-old-a\n+new-a\n@@ -3 +3 @@\n-old-b\n+new-b\n",
            result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task HelpListsComparisonOptions()
    {
        await using var result = await EndToEndHarness.RunScriptAsync("diff --help", EndToEndHarness.BuildTree([]));

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("--strip-trailing-cr", result.StdOut);
        Assert.Contains("-b, --ignore-space-change", result.StdOut);
        Assert.Contains("-w, --ignore-all-space", result.StdOut);
        Assert.Contains("-Z, --ignore-trailing-space", result.StdOut);
        Assert.Contains("-L, --label LABEL", result.StdOut);
        Assert.Empty(result.StdErr);
    }
}
