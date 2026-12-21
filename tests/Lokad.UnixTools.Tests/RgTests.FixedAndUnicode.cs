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
        var fileSystem = new RgTestHost();
        var earlierPattern = new string('a', 4_096) + "b";
        fileSystem.AddFile("/patterns.txt", $"{earlierPattern}\na\n");
        fileSystem.AddFile("/file.txt", new string('a', occurrenceCount));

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
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/patterns.txt", "c\nabcde\n");
        fileSystem.AddFile("/file.txt", "abcde\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-I", "-F", "-o", "-f", "/patterns.txt", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("abcde\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_MultipleFixedLongLaterPatternExpandsPendingWindowBackward()
    {
        var fileSystem = new RgTestHost();
        var content = new string('a', 65_536) + "x" + new string('a', 4_463);
        fileSystem.AddFile("/patterns.txt", $"x\n{content}\n");
        fileSystem.AddFile("/file.txt", content);

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-I", "-F", "-o", "-f", "/patterns.txt", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal($"{content}\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_SingleFixedIgnoreCaseUsesOccurrenceCursor()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", "NEEDLE needle\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-I", "-F", "-i", "-o", "needle", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("NEEDLE\nneedle\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_FixedIgnoreCaseOccurrenceSwitchesToUnicodeAfterAsciiMatch()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", "k K\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-I", "-F", "-i", "-o", "k", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("k\nK\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_FixedIgnoreCaseFallbackRetainsAsciiPrefixOfUnicodeMatch()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", "plain sſ\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-I", "-F", "-i", "-o", "ss", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("sſ\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_FixedUnicodeFallbackPrefersLeftmostLaterAlternative()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/patterns.txt", "c\nabcde\n");
        fileSystem.AddFile("/file.txt", "Kabcde\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-I", "-F", "-i", "-o", "-f", "/patterns.txt", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("abcde\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_FixedIgnoreCaseUsesSimpleUnicodeCaseFolding()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", "ſ K ı\n");
        fileSystem.AddFile("/patterns.txt", "s\nk\nI\n");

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
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", $"{input}\n");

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
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", "a éa a\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-I", "-F", "-w", "-o", "a", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("a\na\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_AsciiFixedSearchDoesNotBuildLargeUnicodeAutomaton()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", "plain text\n");
        var oversizedPattern = new string('a', 40_000);
        fileSystem.AddFile("/patterns.txt", $"{oversizedPattern}\n");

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
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", "é\n");
        var oversizedPattern = new string('a', 40_000);
        fileSystem.AddFile("/patterns.txt", $"{oversizedPattern}\n");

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
        var fileSystem = new RgTestHost();
        var largePattern = new string('s', 70_000);
        fileSystem.AddFile("/file.txt", $"{new string('ſ', largePattern.Length)}\n");
        fileSystem.AddFile("/patterns.txt", $"{largePattern}\n");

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
        var fileSystem = new RgTestHost();
        var earlierPattern = new string('a', 70_000) + "b";
        fileSystem.AddFile("/patterns.txt", $"{earlierPattern}\ns\n");
        fileSystem.AddFile("/file.txt", "ſ\n");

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
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/patterns.txt", "as\ns\n");
        fileSystem.AddFile("/file.txt", "aſx\n");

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
        var fileSystem = new RgTestHost();
        var pattern = new string(patternValue, 20_000);
        fileSystem.AddFile("/file.txt", $"{new string(inputValue, pattern.Length)}\n");
        fileSystem.AddFile("/patterns.txt", $"{pattern}\n");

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
        var fileSystem = new RgTestHost();
        var pattern = new string('I', 20_000);
        fileSystem.AddFile("/file.txt", $"{new string('\u0131', pattern.Length)}\n");
        fileSystem.AddFile("/patterns.txt", $"{pattern}\n");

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
        var fileSystem = new RgTestHost();
        var pattern = new string('s', 20_000);
        var matchingText = new string('ſ', pattern.Length);
        fileSystem.AddFile("/file.txt", $"é{matchingText}\n {matchingText} \n");
        fileSystem.AddFile("/patterns.txt", $"{pattern}\n");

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
        var fileSystem = new RgTestHost();
        var patterns = new StringBuilder();
        for (var index = 0; index < 3_000; index++)
            patterns.Append("absent").Append(index).Append('\n');
        patterns.Append("needle\n");
        fileSystem.AddFile("/patterns.txt", patterns.ToString());
        fileSystem.AddFile("/file.txt", "K needle\n");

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
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", $"K {pattern}\n");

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
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", "éz\n");
        fileSystem.AddFile("/patterns.txt", "z\n\n");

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
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", "\u1FD3\n");
        fileSystem.AddFile("/patterns.txt", "\u0390\n\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-I", "-F", "-i", "-o", "-f", "/patterns.txt", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("\u1FD3\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

}
