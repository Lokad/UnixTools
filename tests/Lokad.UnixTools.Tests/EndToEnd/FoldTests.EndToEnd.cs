using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class FoldTestsEndToEnd
{
    [Theory]
    [InlineData("-w2147483648", "abc", "abc")]
    [InlineData("-ss -w4", "aa bb ccc", "aa \nbb \nccc")]
    [InlineData("--spaces -w4", "aa   b", "aa  \n b")]
    [InlineData("-sw4", "ab cdefgh", "ab \ncdef\ngh")]
    [InlineData("-sw4", "a\u2003bcd", "a\u2003\nbcd")]
    [InlineData("-sw4", "a\u00a0bcd", "a\u00a0bc\nd")]
    [InlineData("-sw4", "ab d\tX", "ab \nd\n\t\nX")]
    [InlineData("-w2", "a\rb\n", "a\rb\n")]
    [InlineData("-bb -w2", "aé界b", "a\né\n界\nb")]
    [InlineData("-bcw2", "a界b", "a界\nb")]
    [InlineData("-cbw2", "a界b", "a\n界\nb")]
    [InlineData("--bytes --characters -w2", "e\u0301a", "e\u0301\na")]
    [InlineData("--characters --bytes -w2", "a\tb\rc", "a\t\nb\r\nc")]
    public async Task Fold_SeparatesByteCharacterAndColumnWidths(string options, string input, string expected)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "fold " + options, EndToEndHarness.BuildTree([]), Utf8Text.Encode(input));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("fold -4")]
    [InlineData("fold --width=1 -4")]
    [InlineData("fold -3 -w4")]
    [InlineData("fold -w 4")]
    [InlineData("fold -w4 -")]
    [InlineData("/usr/bin/fold --width=4")]
    public async Task Fold_WrapsStandardInput(string command)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            command, EndToEndHarness.BuildTree([]), "abcdefghij\nlast"u8.ToArray());

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal("abcd\nefgh\nij\nlast", result.StdOut);
    }

    [Theory]
    [InlineData("", 4, "")]
    [InlineData("\n\n", 4, "\n\n")]
    [InlineData("abcd\nefgh", 4, "abcd\nefgh")]
    [InlineData("ab\rcde", 4, "ab\rcde")]
    [InlineData("a\tb", 4, "a\n\t\nb")]
    [InlineData("\tb", 4, "\t\nb")]
    [InlineData("abcd\bef", 4, "abcd\be\nf")]
    [InlineData("\t\b\b\b\bX", 4, "\t\n\b\b\b\bX")]
    [InlineData("ééé", 2, "éé\né")]
    [InlineData("界界x", 3, "界\n界x")]
    [InlineData("e\u0301e\u0301x", 2, "e\u0301e\u0301\nx")]
    [InlineData("界\u0301x", 1, "界\u0301\nx")]
    [InlineData("😀😀x", 3, "😀\n😀x")]
    [InlineData("abc", int.MaxValue, "abc")]
    public async Task Fold_PreservesCharactersAndLineEndings(string input, int width, string expected)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            $"fold -w {width}", EndToEndHarness.BuildTree([]), Utf8Text.Encode(input));

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal(expected, result.StdOut);
    }

    [Fact]
    public async Task Fold_DefaultsToEightyColumns()
    {
        var firstLine = new string('x', 80);
        await using var result = await EndToEndHarness.RunScriptAsync(
            "fold", EndToEndHarness.BuildTree([]), Utf8Text.Encode(firstLine + "end"));

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal(firstLine + "\nend", result.StdOut);
    }

    [Fact]
    public async Task Fold_ProcessesFilesAndStdinInOrderWithSeparateColumnCounts()
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "fold -w 4 /first - /last",
            EndToEndHarness.BuildTree([("/first", "abc"), ("/last", "ghijk")]),
            "def"u8.ToArray());

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal("abcdefghij\nk", result.StdOut);
    }

    [Fact]
    public async Task Fold_ContinuesAfterMissingInputAndReportsFailure()
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "fold -w 4 /missing /input",
            EndToEndHarness.BuildTree([("/input", "abcde")]));

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("fold: /missing:", result.StdErr);
        Assert.Equal("abcd\ne", result.StdOut);
    }

    [Theory]
    [InlineData("-w 0")]
    [InlineData("--width=-1")]
    [InlineData("-w text")]
    [InlineData("-w 0 -w 2")]
    [InlineData("-w")]
    public async Task Fold_RejectsInvalidOrUnsupportedOptions(string arguments)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "fold " + arguments, EndToEndHarness.BuildTree([]));

        Assert.Equal(1, result.ExitCode);
        Assert.StartsWith("fold:", result.StdErr);
        Assert.Empty(result.StdOut);
    }

    [Fact]
    public async Task Fold_IsDiscoverableAndProvidesHelp()
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "command -v fold; fold --help", EndToEndHarness.BuildTree([]));

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.StartsWith("/usr/bin/fold\nUsage: fold", result.StdOut);
        Assert.Contains("--width", result.StdOut);
    }

    [Fact]
    public async Task Fold_PreservesColumnCountsAcrossInputBatches()
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "fold -w 180", EndToEndHarness.BuildTree([]),
            Utf8Text.Encode(new string('x', 180_000) + "end"));

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal(string.Concat(Enumerable.Repeat(new string('x', 180) + "\n", 1000)) + "end", result.StdOut);
    }

    [Fact]
    public async Task Fold_StreamsLongLinesIntoAnEarlyClosingPipeline()
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "set -o pipefail; fold -w 180 | head -n 2",
            EndToEndHarness.BuildTree([]), Utf8Text.Encode(new string('x', 400_000)));

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal(string.Concat(Enumerable.Repeat(new string('x', 180) + "\n", 2)), result.StdOut);
    }
}
