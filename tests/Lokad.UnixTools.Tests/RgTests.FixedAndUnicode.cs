using System.Text;
using Lokad.UnixTools.Tools.Rg;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    [Fact]
    public async Task Rg_MultipleFixedDenseMatchesRetainLookaheadResults()
    {
        const int occurrenceCount = 8_192;
        await using var fileSystem = new RgTestHost();
        var earlierPattern = new string('a', 4_096) + "b";
        await fileSystem.AddFileAsync("/patterns.txt", $"{earlierPattern}\na\n");
        await fileSystem.AddFileAsync("/file.txt", new string('a', occurrenceCount));

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-I", "-F", "-o", "-f", "/patterns.txt", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(
            occurrenceCount,
            fileSystem.GetOutput(FileDescriptor.StdOut).Count(static value => value == '\n'));
    }

    [Fact]
    public async Task Rg_MultipleFixedPatternsPreferLeftmostLaterAlternative()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/patterns.txt", "c\nabcde\n");
        await fileSystem.AddFileAsync("/file.txt", "abcde\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-I", "-F", "-o", "-f", "/patterns.txt", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("abcde\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_MultipleFixedLongLaterPatternExpandsPendingWindowBackward()
    {
        await using var fileSystem = new RgTestHost();
        var content = new string('a', 65_536) + "x" + new string('a', 4_463);
        await fileSystem.AddFileAsync("/patterns.txt", $"x\n{content}\n");
        await fileSystem.AddFileAsync("/file.txt", content);

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-I", "-F", "-o", "-f", "/patterns.txt", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal($"{content}\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_SingleFixedIgnoreCaseUsesOccurrenceCursor()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/file.txt", "NEEDLE needle\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-I", "-F", "-i", "-o", "needle", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("NEEDLE\nneedle\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_FixedIgnoreCaseOccurrenceSwitchesToUnicodeAfterAsciiMatch()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/file.txt", "k K\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-I", "-F", "-i", "-o", "k", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("k\nK\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_FixedIgnoreCaseFallbackRetainsAsciiPrefixOfUnicodeMatch()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/file.txt", "plain sſ\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-I", "-F", "-i", "-o", "ss", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("sſ\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_FixedUnicodeFallbackPrefersLeftmostLaterAlternative()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/patterns.txt", "c\nabcde\n");
        await fileSystem.AddFileAsync("/file.txt", "Kabcde\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-I", "-F", "-i", "-o", "-f", "/patterns.txt", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("abcde\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_FixedIgnoreCaseUsesSimpleUnicodeCaseFolding()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/file.txt", "ſ K ı\n");
        await fileSystem.AddFileAsync("/patterns.txt", "s\nk\nI\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation(
                "rg", "-I",
                "-F",
                "-i",
                "-o",
                "-f",
                "/patterns.txt",
                "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("ſ\nK\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("\u1C89", "\u1C8A")]
    [InlineData("\u1C8A", "\u1C89")]
    [InlineData("\u1FD3", "\u0390")]
    [InlineData("\u0390", "\u1FD3")]
    [InlineData("\u1FE3", "\u03B0")]
    [InlineData("\u03B0", "\u1FE3")]
    [InlineData("\uA7CB", "\u0264")]
    [InlineData("\u0264", "\uA7CB")]
    [InlineData("\uA7CC", "\uA7CD")]
    [InlineData("\uA7CD", "\uA7CC")]
    [InlineData("\uA7DA", "\uA7DB")]
    [InlineData("\uA7DB", "\uA7DA")]
    [InlineData("\uA7DC", "\u019B")]
    [InlineData("\u019B", "\uA7DC")]
    [InlineData("\uFB05", "\uFB06")]
    [InlineData("\uFB06", "\uFB05")]
    [InlineData("\U00010D50", "\U00010D70")]
    [InlineData("\U00010D70", "\U00010D50")]
    [InlineData("\U00010D65", "\U00010D85")]
    [InlineData("\U00010D85", "\U00010D65")]
    public async Task Rg_FixedIgnoreCaseUsesNativeSimpleFoldMappings(
        string pattern,
        string input)
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/file.txt", $"{input}\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-I", "-q", "-F", "-i", pattern, "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_FixedWordOccurrenceSwitchesToUnicodeAfterAsciiMatch()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/file.txt", "a éa a\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-I", "-F", "-w", "-o", "a", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("a\na\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_AsciiFixedSearchDoesNotBuildLargeUnicodeAutomaton()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/file.txt", "plain text\n");
        var oversizedPattern = new string('a', 40_000);
        await fileSystem.AddFileAsync("/patterns.txt", $"{oversizedPattern}\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-I", "-F", "-i", "-f", "/patterns.txt", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_LazyFixedUnicodeFallbackAcceptsLargeFixedPattern()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/file.txt", "é\n");
        var oversizedPattern = new string('a', 40_000);
        await fileSystem.AddFileAsync("/patterns.txt", $"{oversizedPattern}\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-I", "-F", "-i", "-f", "/patterns.txt", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_LazyFixedUnicodeFallbackMatchesLargeFixedPattern()
    {
        await using var fileSystem = new RgTestHost();
        var largePattern = new string('s', 70_000);
        await fileSystem.AddFileAsync("/file.txt", $"{new string('ſ', largePattern.Length)}\n");
        await fileSystem.AddFileAsync("/patterns.txt", $"{largePattern}\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-I", "-q", "-F", "-i", "-f", "/patterns.txt", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_QuietUnicodeFallbackDoesNotResolveEarlierOccurrences()
    {
        await using var fileSystem = new RgTestHost();
        var earlierPattern = new string('a', 70_000) + "b";
        await fileSystem.AddFileAsync("/patterns.txt", $"{earlierPattern}\ns\n");
        await fileSystem.AddFileAsync("/file.txt", "ſ\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-I", "-q", "-F", "-i", "-f", "/patterns.txt", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_QuietUnicodeWordFallbackRejectsSharedRightBoundary()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/patterns.txt", "as\ns\n");
        await fileSystem.AddFileAsync("/file.txt", "aſx\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation(
                "rg",
                "-q",
                "-F",
                "-i",
                "-w",
                "-f",
                "/patterns.txt",
                "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData('\u0390', '\u1FD3')]
    [InlineData('\u1FD3', '\u0390')]
    [InlineData('\u1C89', '\u1C8A')]
    [InlineData('\uFB05', '\uFB06')]
    public async Task Rg_LargeFixedFallbackUsesCompleteSimpleCaseFolding(
        char patternValue,
        char inputValue)
    {
        await using var fileSystem = new RgTestHost();
        var pattern = new string(patternValue, 20_000);
        await fileSystem.AddFileAsync("/file.txt", $"{new string(inputValue, pattern.Length)}\n");
        await fileSystem.AddFileAsync("/patterns.txt", $"{pattern}\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-I", "-q", "-F", "-i", "-f", "/patterns.txt", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_LargeFixedFallbackDoesNotMergeTurkicCaseFolding()
    {
        await using var fileSystem = new RgTestHost();
        var pattern = new string('I', 20_000);
        await fileSystem.AddFileAsync("/file.txt", $"{new string('\u0131', pattern.Length)}\n");
        await fileSystem.AddFileAsync("/patterns.txt", $"{pattern}\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-I", "-q", "-F", "-i", "-f", "/patterns.txt", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_LargeFixedFallbackAppliesUnicodeWordBoundaries()
    {
        await using var fileSystem = new RgTestHost();
        var pattern = new string('s', 20_000);
        var matchingText = new string('ſ', pattern.Length);
        await fileSystem.AddFileAsync("/file.txt", $"é{matchingText}\n {matchingText} \n");
        await fileSystem.AddFileAsync("/patterns.txt", $"{pattern}\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-I", "-F", "-i", "-w", "-o", "-f", "/patterns.txt", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal($"{matchingText}\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_FixedUnicodeFallbackScansLargePatternSetsOnce()
    {
        await using var fileSystem = new RgTestHost();
        var patterns = new StringBuilder();
        for (var index = 0; index < 3_000; index++)
            patterns.Append("absent").Append(index).Append('\n');
        patterns.Append("needle\n");
        await fileSystem.AddFileAsync("/patterns.txt", patterns.ToString());
        await fileSystem.AddFileAsync("/file.txt", "K needle\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-I", "-F", "-i", "-o", "-f", "/patterns.txt", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("needle\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_FixedUnicodeFallbackMatchesLiteralRegexCharacters()
    {
        const string pattern = @"\*+?|{[()^$.# ";
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/file.txt", $"K {pattern}\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-I", "-F", "-i", "-o", pattern, "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal($"{pattern}\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_FixedUnicodeFallbackPreservesEmptyAlternativeByteOrder()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/file.txt", "éz\n");
        await fileSystem.AddFileAsync("/patterns.txt", "z\n\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-I", "-F", "-i", "-o", "-f", "/patterns.txt", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("\n\nz\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_FixedUnicodeFallbackPreservesSimpleFoldBeforeEmptyAlternative()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/file.txt", "\u1FD3\n");
        await fileSystem.AddFileAsync("/patterns.txt", "\u0390\n\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-I", "-F", "-i", "-o", "-f", "/patterns.txt", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("\u1FD3\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

}
