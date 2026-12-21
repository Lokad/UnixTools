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

        await using var nonEmptyFirst = await EndToEndHarness.RunScriptAsync(
            $"printf 'x\\n' | rg {options} -o -f /non-empty-first.txt",
            tree);
        await using var nonEmptyFirstCount = await EndToEndHarness.RunScriptAsync(
            $"printf 'x\\n' | rg {options} -c -o -f /non-empty-first.txt",
            tree);
        await using var nonEmptyFirstAfterEmptyMatch = await EndToEndHarness.RunScriptAsync(
            $"printf 'yx\\n' | rg {options} -o -f /non-empty-first.txt",
            tree);
        await using var nonEmptyFirstWithoutNonEmptyMatch = await EndToEndHarness.RunScriptAsync(
            $"printf 'y\\n' | rg {options} -c -o -f /non-empty-first.txt",
            tree);
        await using var emptyFirst = await EndToEndHarness.RunScriptAsync(
            $"printf 'x\\n' | rg {options} -o -f /empty-first.txt",
            tree);
        await using var emptyFirstCount = await EndToEndHarness.RunScriptAsync(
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

        await using var unicode = await EndToEndHarness.RunScriptAsync(
            "printf '😀\\n' | rg -o '.'",
            tree);
        await using var multilineUnicode = await EndToEndHarness.RunScriptAsync(
            "printf '😀\\n' | rg -U -o '.'",
            tree);
        await using var pcreUnicode = await EndToEndHarness.RunScriptAsync(
            "printf '😀\\n' | rg -P -o '.'",
            tree);
        await using var twoUnicodeScalars = await EndToEndHarness.RunScriptAsync(
            "printf '😀\\n' | rg -c -o '..'",
            tree);
        await using var emptyFixedCount = await EndToEndHarness.RunScriptAsync(
            "printf 'a\\né\\n' | rg -F -c -o ''",
            tree);
        await using var lineStartCount = await EndToEndHarness.RunScriptAsync(
            "printf 'a\\nb\\n' | rg -c -o '^'",
            tree);
        await using var multilineLineStartCount = await EndToEndHarness.RunScriptAsync(
            "printf 'a\\nb\\n' | rg -U -c -o '^'",
            tree);
        await using var multilineTrailingEof = await EndToEndHarness.RunScriptAsync(
            "printf 'a\\nb\\n' | rg -U -c -o '\\z'",
            tree);
        await using var emptyInput = await EndToEndHarness.RunScriptAsync(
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

        await using var accentedCase = await EndToEndHarness.RunScriptAsync(
            "printf 'É\\n' | rg -F -i -o 'é'",
            tree);
        await using var compatibilityFold = await EndToEndHarness.RunScriptAsync(
            "printf 'K\\n' | rg -F -i -o 'k'",
            tree);
        await using var reverseCompatibilityFold = await EndToEndHarness.RunScriptAsync(
            "printf 'k\\n' | rg -F -i -o 'K'",
            tree);
        await using var adjacentUnicodeWord = await EndToEndHarness.RunScriptAsync(
            "printf 'éé\\n' | rg -F -w -o 'é'",
            tree);
        await using var asciiPatternBeforeUnicodeWord = await EndToEndHarness.RunScriptAsync(
            "printf 'xé\\n' | rg -F -w -q 'x'",
            tree);
        await using var quietCase = await EndToEndHarness.RunScriptAsync(
            "printf 'É\\n' | rg -F -i -q 'é'",
            tree);
        await using var uppercaseSmartCase = await EndToEndHarness.RunScriptAsync(
            "printf 'é\\n' | rg -F -S -q 'É'",
            tree);
        await using var lowercaseSmartCase = await EndToEndHarness.RunScriptAsync(
            "printf 'É\\n' | rg -F -S -q 'é'",
            tree);
        await using var nonEmptyFirst = await EndToEndHarness.RunScriptAsync(
            "printf 'É\\n' | rg -F -i -o -f /non-empty-first.txt",
            tree);
        await using var emptyFirstCount = await EndToEndHarness.RunScriptAsync(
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

        await using var defaultRegex = await EndToEndHarness.RunScriptAsync(
            "printf '😀\\n' | rg -c -o 'x*'",
            tree);
        await using var pcre2Regex = await EndToEndHarness.RunScriptAsync(
            "printf '😀\\n' | rg -P -c -o 'x*'",
            tree);
        await using var adjacentPositive = await EndToEndHarness.RunScriptAsync(
            "printf 'xy\\n' | rg -c -o 'x*'",
            tree);
        await using var unicodeAssertion = await EndToEndHarness.RunScriptAsync(
            "printf '😀\\n' | rg -c -o '\\B'",
            tree);
        await using var pcre2Lookahead = await EndToEndHarness.RunScriptAsync(
            "printf '😀\\n' | rg -P -c -o '(?=x*)'",
            tree);
        await using var pcre2ResetStart = await EndToEndHarness.RunScriptAsync(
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

        await using var unicodeMatch = await EndToEndHarness.RunScriptAsync(
            $"printf 'é\\n' | rg {options} -o '\\w*'",
            tree);
        await using var unicodeCount = await EndToEndHarness.RunScriptAsync(
            $"printf 'é\\n' | rg {options} -c -o '\\w*'",
            tree);
        await using var emptyUnicodeCount = await EndToEndHarness.RunScriptAsync(
            $"printf '😀\\n' | rg {options} -c -o '\\w*'",
            tree);
        await using var mixedAlternatives = await EndToEndHarness.RunScriptAsync(
            $"printf '😀\\n' | rg {options} -c -o -f /patterns.txt",
            tree);
        await using var inlineMixedAlternatives = await EndToEndHarness.RunScriptAsync(
            $"printf '😀\\n' | rg {options} -c -o '\\b|x*'",
            tree);
        await using var consumingByteAlternative = await EndToEndHarness.RunScriptAsync(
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

        await using var count = await EndToEndHarness.RunScriptAsync(
            $"printf 'y' | rg {options} -c -o 'x*'",
            tree);
        await using var output = await EndToEndHarness.RunScriptAsync(
            $"printf 'y' | rg {options} -o 'x*'",
            tree);
        await using var soleTerminalMatch = await EndToEndHarness.RunScriptAsync(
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

        await using var regex = await EndToEndHarness.RunScriptAsync(
            "printf 'a\\r\\n' | rg -c '\\r'",
            tree);
        await using var nullable = await EndToEndHarness.RunScriptAsync(
            "printf 'y\\r\\n' | rg -c -o 'x*'",
            tree);
        await using var patternFile = await EndToEndHarness.RunScriptAsync(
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

        await using var word = await EndToEndHarness.RunScriptAsync(
            $"printf 'y\\n' | rg {options} -c -o 'x*'",
            tree);
        await using var unicode = await EndToEndHarness.RunScriptAsync(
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

        await using var regex = await EndToEndHarness.RunScriptAsync(
            "printf 'a b\n' | rg -c -o -w ''",
            tree);
        await using var fixedString = await EndToEndHarness.RunScriptAsync(
            "printf 'a b\n' | rg -F -c -o -w ''",
            tree);
        await using var patternFile = await EndToEndHarness.RunScriptAsync(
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

        await using var result = await EndToEndHarness.RunScriptAsync(
            $"rg -I {options} needle /file.txt",
            tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("1:needle\n", result.StdOut);
    }

}
