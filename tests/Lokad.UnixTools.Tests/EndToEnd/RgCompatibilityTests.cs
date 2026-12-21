using System.Threading.Tasks;

namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class RgCompatibilityTests
{
    [Theory]
    [InlineData("")]
    [InlineData("-F")]
    [InlineData("-U")]
    [InlineData("-U -F")]
    public async Task Rg_OnlyMatchingHonorsEmptyPatternOrder(string options)
    {
        var tree = EndToEndHarness.BuildTree([
            ("/non-empty-first.txt", "x\n\n"),
            ("/empty-first.txt", "\nx\n")
        ]);

        var nonEmptyFirst = await EndToEndHarness.RunScriptAsync(
            $"printf 'x\\n' | rg {options} -o -f /non-empty-first.txt",
            tree);
        var nonEmptyFirstCount = await EndToEndHarness.RunScriptAsync(
            $"printf 'x\\n' | rg {options} -c -o -f /non-empty-first.txt",
            tree);
        var nonEmptyFirstAfterEmptyMatch = await EndToEndHarness.RunScriptAsync(
            $"printf 'yx\\n' | rg {options} -o -f /non-empty-first.txt",
            tree);
        var nonEmptyFirstWithoutNonEmptyMatch = await EndToEndHarness.RunScriptAsync(
            $"printf 'y\\n' | rg {options} -c -o -f /non-empty-first.txt",
            tree);
        var emptyFirst = await EndToEndHarness.RunScriptAsync(
            $"printf 'x\\n' | rg {options} -o -f /empty-first.txt",
            tree);
        var emptyFirstCount = await EndToEndHarness.RunScriptAsync(
            $"printf 'x\\n' | rg {options} -c -o -f /empty-first.txt",
            tree);

        Assert.Equal("x\n", nonEmptyFirst.StdOut);
        Assert.Equal("1\n", nonEmptyFirstCount.StdOut);
        Assert.Equal("\nx\n", nonEmptyFirstAfterEmptyMatch.StdOut);
        Assert.Equal("2\n", nonEmptyFirstWithoutNonEmptyMatch.StdOut);
        Assert.Equal("\n\n", emptyFirst.StdOut);
        Assert.Equal("2\n", emptyFirstCount.StdOut);
    }

    [Fact]
    public async Task Rg_OnlyMatchingHandlesUnicodeAndZeroWidthMatches()
    {
        var tree = EndToEndHarness.BuildTree([]);

        var unicode = await EndToEndHarness.RunScriptAsync(
            "printf '😀\\n' | rg -o '.'",
            tree);
        var multilineUnicode = await EndToEndHarness.RunScriptAsync(
            "printf '😀\\n' | rg -U -o '.'",
            tree);
        var pcreUnicode = await EndToEndHarness.RunScriptAsync(
            "printf '😀\\n' | rg -P -o '.'",
            tree);
        var twoUnicodeScalars = await EndToEndHarness.RunScriptAsync(
            "printf '😀\\n' | rg -c -o '..'",
            tree);
        var emptyFixedCount = await EndToEndHarness.RunScriptAsync(
            "printf 'a\\né\\n' | rg -F -c -o ''",
            tree);
        var lineStartCount = await EndToEndHarness.RunScriptAsync(
            "printf 'a\\nb\\n' | rg -c -o '^'",
            tree);
        var multilineLineStartCount = await EndToEndHarness.RunScriptAsync(
            "printf 'a\\nb\\n' | rg -U -c -o '^'",
            tree);
        var multilineTrailingEof = await EndToEndHarness.RunScriptAsync(
            "printf 'a\\nb\\n' | rg -U -c -o '\\z'",
            tree);
        var emptyInput = await EndToEndHarness.RunScriptAsync(
            "printf '' | rg -U -c -o ''",
            tree);

        Assert.Equal("😀\n", unicode.StdOut);
        Assert.Equal("😀\n", multilineUnicode.StdOut);
        Assert.Equal("😀\n", pcreUnicode.StdOut);
        Assert.Equal(1, twoUnicodeScalars.ExitCode);
        Assert.Equal(string.Empty, twoUnicodeScalars.StdOut);
        Assert.Equal("5\n", emptyFixedCount.StdOut);
        Assert.Equal("2\n", lineStartCount.StdOut);
        Assert.Equal("2\n", multilineLineStartCount.StdOut);
        Assert.Equal(1, multilineTrailingEof.ExitCode);
        Assert.Equal(string.Empty, multilineTrailingEof.StdOut);
        Assert.Equal(1, emptyInput.ExitCode);
        Assert.Equal(string.Empty, emptyInput.StdOut);
    }

    [Fact]
    public async Task Rg_FixedStringCaseAndWordModesUseUnicodeSemantics()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/non-empty-first.txt", "é\n\n"),
            ("/empty-first.txt", "\né\n")
        ]);

        var accentedCase = await EndToEndHarness.RunScriptAsync(
            "printf 'É\\n' | rg -F -i -o 'é'",
            tree);
        var compatibilityFold = await EndToEndHarness.RunScriptAsync(
            "printf 'K\\n' | rg -F -i -o 'k'",
            tree);
        var reverseCompatibilityFold = await EndToEndHarness.RunScriptAsync(
            "printf 'k\\n' | rg -F -i -o 'K'",
            tree);
        var adjacentUnicodeWord = await EndToEndHarness.RunScriptAsync(
            "printf 'éé\\n' | rg -F -w -o 'é'",
            tree);
        var asciiPatternBeforeUnicodeWord = await EndToEndHarness.RunScriptAsync(
            "printf 'xé\\n' | rg -F -w -q 'x'",
            tree);
        var quietCase = await EndToEndHarness.RunScriptAsync(
            "printf 'É\\n' | rg -F -i -q 'é'",
            tree);
        var uppercaseSmartCase = await EndToEndHarness.RunScriptAsync(
            "printf 'é\\n' | rg -F -S -q 'É'",
            tree);
        var lowercaseSmartCase = await EndToEndHarness.RunScriptAsync(
            "printf 'É\\n' | rg -F -S -q 'é'",
            tree);
        var nonEmptyFirst = await EndToEndHarness.RunScriptAsync(
            "printf 'É\\n' | rg -F -i -o -f /non-empty-first.txt",
            tree);
        var emptyFirstCount = await EndToEndHarness.RunScriptAsync(
            "printf 'É\\n' | rg -F -i -c -o -f /empty-first.txt",
            tree);

        Assert.Equal("É\n", accentedCase.StdOut);
        Assert.Equal("K\n", compatibilityFold.StdOut);
        Assert.Equal("k\n", reverseCompatibilityFold.StdOut);
        Assert.Equal(1, adjacentUnicodeWord.ExitCode);
        Assert.Equal(string.Empty, adjacentUnicodeWord.StdOut);
        Assert.Equal(1, asciiPatternBeforeUnicodeWord.ExitCode);
        Assert.Equal(string.Empty, asciiPatternBeforeUnicodeWord.StdOut);
        Assert.Equal(0, quietCase.ExitCode);
        Assert.Equal(string.Empty, quietCase.StdOut);
        Assert.Equal(1, uppercaseSmartCase.ExitCode);
        Assert.Equal(string.Empty, uppercaseSmartCase.StdOut);
        Assert.Equal(0, lowercaseSmartCase.ExitCode);
        Assert.Equal(string.Empty, lowercaseSmartCase.StdOut);
        Assert.Equal("É\n", nonEmptyFirst.StdOut);
        Assert.Equal("3\n", emptyFirstCount.StdOut);
    }

    [Fact]
    public async Task Rg_NullableRegexAdvancesByByteAfterEmptyMatches()
    {
        var tree = EndToEndHarness.BuildTree([]);

        var defaultRegex = await EndToEndHarness.RunScriptAsync(
            "printf '😀\\n' | rg -c -o 'x*'",
            tree);
        var pcre2Regex = await EndToEndHarness.RunScriptAsync(
            "printf '😀\\n' | rg -P -c -o 'x*'",
            tree);
        var adjacentPositive = await EndToEndHarness.RunScriptAsync(
            "printf 'xy\\n' | rg -c -o 'x*'",
            tree);
        var unicodeAssertion = await EndToEndHarness.RunScriptAsync(
            "printf '😀\\n' | rg -c -o '\\B'",
            tree);
        var pcre2Lookahead = await EndToEndHarness.RunScriptAsync(
            "printf '😀\\n' | rg -P -c -o '(?=x*)'",
            tree);
        var pcre2ResetStart = await EndToEndHarness.RunScriptAsync(
            "printf '😀\\n' | rg -P -c -o '\\K'",
            tree);

        Assert.Equal("5\n", defaultRegex.StdOut);
        Assert.Equal("5\n", pcre2Regex.StdOut);
        Assert.Equal("2\n", adjacentPositive.StdOut);
        Assert.Equal("2\n", unicodeAssertion.StdOut);
        Assert.Equal("5\n", pcre2Lookahead.StdOut);
        Assert.Equal("5\n", pcre2ResetStart.StdOut);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-P")]
    [InlineData("-U")]
    [InlineData("-P -U")]
    public async Task Rg_NullableRegexPrefersUnicodeMatchesAndKeepsSafeAlternatives(string options)
    {
        var tree = EndToEndHarness.BuildTree([
            ("/patterns.txt", "\\b\nx*\n")
        ]);

        var unicodeMatch = await EndToEndHarness.RunScriptAsync(
            $"printf 'é\\n' | rg {options} -o '\\w*'",
            tree);
        var unicodeCount = await EndToEndHarness.RunScriptAsync(
            $"printf 'é\\n' | rg {options} -c -o '\\w*'",
            tree);
        var emptyUnicodeCount = await EndToEndHarness.RunScriptAsync(
            $"printf '😀\\n' | rg {options} -c -o '\\w*'",
            tree);
        var mixedAlternatives = await EndToEndHarness.RunScriptAsync(
            $"printf '😀\\n' | rg {options} -c -o -f /patterns.txt",
            tree);
        var inlineMixedAlternatives = await EndToEndHarness.RunScriptAsync(
            $"printf '😀\\n' | rg {options} -c -o '\\b|x*'",
            tree);
        var consumingByteAlternative = await EndToEndHarness.RunScriptAsync(
            $"printf '😀\\n' | rg {options} -c -o '\\x80|x*'",
            tree);

        Assert.Equal("é\n", unicodeMatch.StdOut);
        Assert.Equal("1\n", unicodeCount.StdOut);
        Assert.Equal("5\n", emptyUnicodeCount.StdOut);
        Assert.Equal("5\n", mixedAlternatives.StdOut);
        Assert.Equal("5\n", inlineMixedAlternatives.StdOut);
        Assert.Equal("5\n", consumingByteAlternative.StdOut);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-P")]
    [InlineData("-U")]
    [InlineData("-P -U")]
    public async Task Rg_OnlyMatchingSuppressesRedundantTerminalEmptyMatch(string options)
    {
        var tree = EndToEndHarness.BuildTree([]);

        var count = await EndToEndHarness.RunScriptAsync(
            $"printf 'y' | rg {options} -c -o 'x*'",
            tree);
        var output = await EndToEndHarness.RunScriptAsync(
            $"printf 'y' | rg {options} -o 'x*'",
            tree);
        var soleTerminalMatch = await EndToEndHarness.RunScriptAsync(
            $"printf 'y' | rg {options} -o '\\z'",
            tree);

        Assert.Equal("1\n", count.StdOut);
        Assert.Equal(options == "-P -U" ? string.Empty : "\n", output.StdOut);
        Assert.Equal("y\n", soleTerminalMatch.StdOut);
    }

    [Fact]
    public async Task Rg_TreatsCarriageReturnAsLineContent()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/patterns.txt", "\r\n")
        ]);

        var regex = await EndToEndHarness.RunScriptAsync(
            "printf 'a\\r\\n' | rg -c '\\r'",
            tree);
        var nullable = await EndToEndHarness.RunScriptAsync(
            "printf 'y\\r\\n' | rg -c -o 'x*'",
            tree);
        var patternFile = await EndToEndHarness.RunScriptAsync(
            "printf 'a\\r\\n' | rg -F -c -o -f /patterns.txt",
            tree);

        Assert.Equal("1\n", regex.StdOut);
        Assert.Equal("3\n", nullable.StdOut);
        Assert.Equal("1\n", patternFile.StdOut);
    }

    [Theory]
    [InlineData("-w", "2\n")]
    [InlineData("-P -w", "5\n")]
    [InlineData("-U -w", "2\n")]
    [InlineData("-P -U -w", "5\n")]
    public async Task Rg_NullableWordRegexUsesRipgrepBoundaries(string options, string unicodeCount)
    {
        var tree = EndToEndHarness.BuildTree([]);

        var word = await EndToEndHarness.RunScriptAsync(
            $"printf 'y\\n' | rg {options} -c -o 'x*'",
            tree);
        var unicode = await EndToEndHarness.RunScriptAsync(
            $"printf '😀\\n' | rg {options} -c -o 'x*'",
            tree);

        Assert.Equal(1, word.ExitCode);
        Assert.Equal(string.Empty, word.StdOut);
        Assert.Equal(unicodeCount, unicode.StdOut);
    }

    [Fact]
    public async Task Rg_EmptyWordPatternDoesNotMatchEveryByte()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/patterns.txt", "\na\n")
        ]);

        var regex = await EndToEndHarness.RunScriptAsync(
            "printf 'a b\n' | rg -c -o -w ''",
            tree);
        var fixedString = await EndToEndHarness.RunScriptAsync(
            "printf 'a b\n' | rg -F -c -o -w ''",
            tree);
        var patternFile = await EndToEndHarness.RunScriptAsync(
            "printf 'a b\n' | rg -c -o -w -f /patterns.txt",
            tree);

        Assert.Equal(1, regex.ExitCode);
        Assert.Equal(string.Empty, regex.StdOut);
        Assert.Equal(1, fixedString.ExitCode);
        Assert.Equal(string.Empty, fixedString.StdOut);
        Assert.Equal("1\n", patternFile.StdOut);
    }

    [Theory]
    [InlineData("-n -n")]
    [InlineData("-nn")]
    public async Task Rg_RepeatedLineNumberIsIdempotent(string options)
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file.txt", "needle\n")
        ]);

        var result = await EndToEndHarness.RunScriptAsync(
            $"rg -I {options} needle /file.txt",
            tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("1:needle\n", result.StdOut);
    }

}
