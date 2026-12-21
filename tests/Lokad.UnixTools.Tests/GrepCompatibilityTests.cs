using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

[Collection(nameof(TextUtilityCompatibilityCollection))]
public sealed class GrepCompatibilityTests
{
    [Fact]
    public async Task Grep_RecursiveNullFileListSkipsBinaryExtensionAndAppliesInclude()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/src/nested");
        fileSystem.AddFile("/src/keep.src", "needle\n");
        fileSystem.AddFile("/src/nested/binary.pdf", "needle\n");
        fileSystem.AddFile("/src/ignored.txt", "needle\n");

        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            "-RIlZ",
            "--include=*.src",
            "--include=*.pdf",
            "needle",
            "/src")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/src/keep.src\0", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Grep_IgnoreBinaryDoesNotInspectFileContent()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/content.src", "needle\0binary\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            "-Il",
            "needle",
            "/content.src")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/content.src\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-aI", 1, "")]
    [InlineData("-Ia", 0, "needle\n")]
    public async Task Grep_UsesTheLastBinaryModeInAShortOptionGroup(
        string options,
        int expectedExitCode,
        string expectedOutput)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/content.pdf", "needle\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            options,
            "needle",
            "/content.pdf")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(expectedExitCode, exitCode);
        Assert.Equal(expectedOutput, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("--text", "--binary-files=without-match", 1, "")]
    [InlineData("--binary-files=without-match", "--text", 0, "needle\n")]
    public async Task Grep_UsesTheLastBinaryModeLongOption(
        string firstOption,
        string secondOption,
        int expectedExitCode,
        string expectedOutput)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/content.pdf", "needle\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            firstOption,
            secondOption,
            "needle",
            "/content.pdf")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(expectedExitCode, exitCode);
        Assert.Equal(expectedOutput, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-aa")]
    [InlineData("-cc")]
    [InlineData("-EE")]
    [InlineData("-FF")]
    [InlineData("-HH")]
    [InlineData("-ii")]
    [InlineData("-II")]
    [InlineData("-ll")]
    [InlineData("-nn")]
    [InlineData("-oo")]
    [InlineData("-PP")]
    [InlineData("-qq")]
    [InlineData("-rR")]
    [InlineData("-ss")]
    [InlineData("-vv")]
    [InlineData("-ww")]
    [InlineData("-xx")]
    [InlineData("-ZZ")]
    [InlineData("--quiet")]
    public void Grep_RepeatedBooleanOptionsAreIdempotent(string option)
    {
        Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", option, option, "needle")));
    }

    [Fact]
    public void Grep_RepeatedBooleanAliasesAreIdempotent()
    {
        Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            "--only-matching",
            "-o",
            "needle")));
    }

    [Theory]
    [InlineData("-IaI", 1, "")]
    [InlineData("-IaIa", 0, "needle\n")]
    public async Task Grep_RepeatedBinaryOptionsStillUseTheLastOccurrence(
        string options,
        int expectedExitCode,
        string expectedOutput)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/content.pdf", "needle\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            options,
            "needle",
            "/content.pdf")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(expectedExitCode, exitCode);
        Assert.Equal(expectedOutput, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_WholeLineRequiresTheEntireLineToMatch()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "value\nvalue suffix\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "-x", "value", "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("value\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_HelpDoesNotRequireAPattern()
    {
        var fileSystem = new MockFileSystem();
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "--help")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        var output = fileSystem.GetOutput(FileDescriptor.StdOut);
        Assert.StartsWith("Usage: grep [OPTION]... PATTERN [FILE]...\n", output);
        Assert.Contains("-C, --context=NUM", output);
        Assert.DoesNotContain('\r', output);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Grep_BinaryFilesWithoutMatchSkipsKnownBinaryExtension()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/binary.pdf", "needle\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            "--binary-files=without-match",
            "needle",
            "/binary.pdf")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-A", "1", "-B1")]
    [InlineData("-C", "1")]
    [InlineData("-C1")]
    [InlineData("-nC1")]
    [InlineData("--context", "1")]
    [InlineData("--context=1")]
    public async Task Grep_ContextSupportsAttachedAndSpacedCounts(params string[] options)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "zero\nbefore\nmatch\nafter\ngap\nmatch\nafter-two\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            ["-n", .. options, "match", "/file.txt"])));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(
            "2-before\n3:match\n4-after\n5-gap\n6:match\n7-after-two\n",
            fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("2-b\n3-c\n4:match\n5-e\n", "-A1", "-C2")]
    [InlineData("2-b\n3-c\n4:match\n5-e\n", "-C2", "-A1")]
    [InlineData("4:match\n5-e\n6-f\n", "-B0", "-C2")]
    [InlineData("4:match\n5-e\n6-f\n", "-C2", "-B0")]
    [InlineData("4:match\n", "-A0", "-B0", "-C2")]
    [InlineData("4:match\n", "-C0")]
    public async Task Grep_ContextUsesExplicitBeforeAndAfterCounts(string expected, params string[] options)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("a\nb\nc\nmatch\ne\nf\ng\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            ["-n", .. options, "match"])));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(expected, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("context length must be non-negative", "-C", "-1")]
    [InlineData("context length must be non-negative", "--context=-1")]
    [InlineData("invalid value", "-C", "not-a-number")]
    [InlineData("invalid value", "--context=2147483648")]
    [InlineData("expects a value", "-C")]
    public async Task Grep_ContextRejectsInvalidCounts(string expectedError, params string[] options)
    {
        var fileSystem = new MockFileSystem();
        var tool = Assert.IsType<Error>(SearchTestTools.ParseGrep(BuildInvocation("grep", options)));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        var error = fileSystem.GetOutput(FileDescriptor.StdErr);
        Assert.StartsWith("grep: ", error);
        Assert.Contains(expectedError, error);
    }

    [Theory]
    [InlineData("zero\nmatch\nafter\ngap\nmatch\nafter-two\n", "match\n--\nmatch\n")]
    [InlineData("zero\nmatch\nafter\nmatch\nafter-two\n", "match\nmatch\n")]
    public async Task Grep_OnlyMatchingContextPreservesGroupSeparators(
        string input,
        string expected)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", input);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            "-o",
            "-A",
            "1",
            "match",
            "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(expected, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_OnlyMatchingContextSaturatesLargeAfterCounts()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "match\ngap\nmatch\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            "-o",
            "-A2147483647",
            "match",
            "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("match\nmatch\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-xw")]
    [InlineData("-Exw")]
    [InlineData("-Pxw")]
    public async Task Grep_WholeLineWordMatchAcceptsPunctuation(string options)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("@\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", options, "@")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("@\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-w")]
    [InlineData("-Ew")]
    [InlineData("-Pw")]
    [InlineData("-Fw")]
    public async Task Grep_WordMatchAcceptsPunctuation(string options)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("@\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", options, "@")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("@\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_FixedEmptyPatternHonorsWordBoundaries()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("abc\n---\n\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "-Fwc", string.Empty)));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("2\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_PerlRegexSupportsLookbehind()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "id=42\nid=x\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            "-Po",
            "(?<=id=)\\d+",
            "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("42\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("id=42", true)]
    [InlineData("\uFFFD", false)]
    public async Task Grep_PerlTextSearchPreservesMalformedUtf8(string pattern, bool matches)
    {
        var fileSystem = new MockFileSystem();
        byte[] input = [0xff, .. "id=42\n"u8];
        fileSystem.SetStandardInputBytes(input);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "-aP", pattern)));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(matches ? 0 : 1, exitCode);
        Assert.Equal(matches ? input : [], fileSystem.GetOutputBytes(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-P", "^alpha$")]
    [InlineData("-P", "^(?:alpha)$")]
    [InlineData("-Po", "^(?:alpha)$")]
    [InlineData("-Po", "(*CR)^(?:alpha)$")]
    public async Task Grep_PerlAnchorsTreatCarriageReturnAsData(string options, string pattern)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("alpha\r\nalpha\nxalpha\nalphax\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", options, pattern)));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Equal("alpha\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_PerlRegexAcceptsNativeCalloutSyntax()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("ab\nac\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "-P", "^a(?C1)b$")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Equal("ab\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Grep_PerlGraphemeMatchesGnuGrep()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("\u0915\u094D\u0937\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "-P", @"\A\X\z")));

        Assert.Equal(1, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutputBytes(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Grep_PerlGraphemeCountIsIndependentOfRecordOrder(bool longLineFirst)
    {
        const string GraphemeLine = "\u0915\u094D\u0937\n";
        var longLine = new string('a', 8 * 1024 * 1024) + "\n";
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput(longLineFirst ? longLine + GraphemeLine : GraphemeLine + longLine);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "-Pc", @"\A\X\z|a+")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Equal("1\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("a(?=b)")]
    [InlineData("b")]
    public async Task Grep_PerlLineSelectionScansLongLines(string pattern)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput(new string('a', 4 * 1024 * 1024) + "b\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "-Pc", pattern)));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Equal("1\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_PerlCompileDepthLimitReturnsDiagnostic()
    {
        var fileSystem = new MockFileSystem();
        var pattern = string.Concat(Enumerable.Repeat("(?:", 256)) + "a" + new string(')', 256);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "-P", pattern)));

        Assert.Equal(2, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Contains("parentheses are too deeply nested", fileSystem.GetOutput(FileDescriptor.StdErr),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Grep_PerlOnlyMatchingFindsTextAfterMalformedUtf8()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInputBytes([.. "id=7\n"u8, 0xff, .. "id=42\nid=9\n"u8]);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            "-aoP",
            "(?<=id=)\\d+")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("7\n42\n9\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData(@"\x{FFFD}")]
    [InlineData(@"(?<=.)id")]
    public async Task Grep_PerlOnlyMatchingTreatsMalformedUtf8AsABarrier(string pattern)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInputBytes([0xff, .. "id=42\n"u8]);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "-aPo", pattern)));

        Assert.Equal(1, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutputBytes(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData(@"\G.", "a\nb\nc\nd\n", 0)]
    [InlineData(@"\A.", "a\nc\n", 0)]
    [InlineData(@".\z", "b\nd\n", 0)]
    [InlineData("^.", "", 1)]
    [InlineData(".$", "", 1)]
    public async Task Grep_PerlAnchorsAcrossMalformedUtf8(string pattern, string expectedOutput, int expectedStatus)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInputBytes([0xff, .. "ab"u8, 0xff, .. "cd"u8, 0xff, (byte)'\n']);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "-aPo", pattern)));

        Assert.Equal(expectedStatus, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Equal(expectedOutput, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("C2610A", "^$", true)]
    [InlineData("E2820A", "^$", true)]
    [InlineData("FF610A", "^$", false)]
    [InlineData("FFC2610A", "^$", false)]
    [InlineData("FFC2610A", @"\A\z", true)]
    [InlineData("61C2620A", @"\A\z", false)]
    public async Task Grep_PerlEmptyMatchesAtMalformedUtf8(string hex, string pattern, bool matches)
    {
        var fileSystem = new MockFileSystem();
        var input = Convert.FromHexString(hex);
        fileSystem.SetStandardInputBytes(input);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "-aP", pattern)));

        Assert.Equal(matches ? 0 : 1, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Equal(matches ? input : [], fileSystem.GetOutputBytes(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData(@"\C", "C30A780AF00A")]
    [InlineData(@"\A\C", "C30A780A")]
    public async Task Grep_PerlByteMatchesResumeAtTheNextScalar(string pattern, string expectedHex)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("éx🙂\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "-aPo", pattern)));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Equal(Convert.FromHexString(expectedHex), fileSystem.GetOutputBytes(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Grep_PerlByteMatchRestartPreservesLaterLookbehind(bool malformedPrefix)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInputBytes(malformedPrefix ? [0xff, .. "éxy\n"u8] : "éxy\n"u8.ToArray());
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "-aPo", @"\A\C|x|(?<=éx)y")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Equal(Convert.FromHexString("C30A780A790A"), fileSystem.GetOutputBytes(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_PerlOnlyMatchingPreservesUtf8ByteSlices()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("é 😀\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            "-oP",
            "é|😀")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("é\n😀\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_PerlOnlyMatchingAdvancesEmptyUtf8MatchesByRune()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("é\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            "-oP",
            "(?=.)")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-P")]
    [InlineData("-oP")]
    public async Task Grep_PerlMatchLimitReturnsDiagnostic(string options)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput(new string('a', 30) + "b\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            options,
            "^(a+)+$")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Contains(
            "grep: Perl regular expression matching failed: match limit exceeded\n",
            fileSystem.GetOutput(FileDescriptor.StdErr),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("-E")]
    [InlineData("-oE")]
    public async Task Grep_PosixMatchLimitReturnsDiagnostic(string options)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput(new string('a', 30) + "b\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            options,
            "^(a+)+$")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Contains(
            "grep: regular expression matching failed: match limit exceeded\n",
            fileSystem.GetOutput(FileDescriptor.StdErr),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("-n", @"^\(a\|b\)*$", true)]
    [InlineData("-nE", "^(a|b)*$", true)]
    [InlineData("-no", @"^\(a\|b\)*$", true)]
    [InlineData("-noE", "^(a|b)*$", true)]
    [InlineData("-n", @"^\(a\|b\)*$", false)]
    [InlineData("-nE", "^(a|b)*$", false)]
    [InlineData("-no", @"^\(a\|b\)*$", false)]
    [InlineData("-noE", "^(a|b)*$", false)]
    public async Task Grep_RepeatedGroupsSurviveJitStackExhaustion(string options, string pattern, bool matches)
    {
        var line = new string('a', 1024) + (matches ? "" : "!");
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput(line + "\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", options, pattern)));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(matches ? 0 : 1, exitCode);
        Assert.Equal(matches ? "1:" + line + "\n" : "", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-E")]
    [InlineData("-oE")]
    public async Task Grep_JitStackFallbackPreservesRunawayPatternLimit(string options)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput(new string('a', 1024) + "b\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", options, "^(a|aa)*$")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("grep: regular expression matching failed: match limit exceeded\n",
            fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-n", @"table.*500\|tableMax\|table.*limit\|rowCount")]
    [InlineData("-E", "table.*500|tableMax|table.*limit|rowCount")]
    public async Task Grep_PosixRegexReportsNoMatchForLongLines(string options, string pattern)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("<table>" + new string('x', 200_000) + "</table>\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", options, pattern)));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-n", @"table.*500\|tableMax\|table.*limit\|rowCount")]
    [InlineData("-nE", "table.*500|tableMax|table.*limit|rowCount")]
    [InlineData("-no", @"table.*500\|tableMax\|table.*limit\|rowCount")]
    [InlineData("-noE", "table.*500|tableMax|table.*limit|rowCount")]
    public async Task Grep_PosixRegexFindsLongMatchesAndSubsequentLines(string options, string pattern)
    {
        var longPrefix = "table" + new string('x', 200_000);
        var longMatch = longPrefix + "500";
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", longPrefix + "none\n" + longMatch + "\nrowCount\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", options, pattern, "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, exitCode);
        Assert.Equal("2:" + longMatch + "\n3:rowCount\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-Rn", @"table.*500\|tableMax\|table.*limit\|rowCount")]
    [InlineData("-RnE", "table.*500|tableMax|table.*limit|rowCount")]
    public async Task Grep_RecursiveRegexSearchContinuesAfterLongLines(string options, string pattern)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/docs");
        fileSystem.AddFile("/docs/01-icons.md", "<table>" + new string('x', 200_000) + "</table>\n");
        fileSystem.AddFile("/docs/02-result.md", "rowCount\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", options, pattern, "/docs")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/docs/02-result.md:1:rowCount\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Grep_OnlyMatchingPrintsEveryExtendedRegexMatch()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "bounds 8 and 120\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            "-oE",
            "[0-9]+",
            "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("8\n120\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_OnlyMatchingRepeatsTheLinePrefixForEveryMatch()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a a\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            "-noE",
            "a",
            "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("1:a\n1:a\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("a|aa", "aa", "aa\n")]
    [InlineData("a(b|bb)", "abb", "abb\n")]
    public async Task Grep_OnlyMatchingUsesPosixLeftmostLongestMatches(
        string pattern,
        string input,
        string expected)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", input + "\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            "-oE",
            pattern,
            "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(expected, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_OnlyMatchingCountsEmptyMatchesWithoutPrintingThem()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "\nvalue\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            "-Fxo",
            string.Empty,
            "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("\\(a\\)\\1", "aabc", "aa\n")]
    [InlineData("\\(a\\|aa\\)\\1", "aaaa", "aaaa\n")]
    public async Task Grep_OnlyMatchingFallsBackForNonRegularBreConstructs(
        string pattern,
        string input,
        string expected)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", input + "\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            "-o",
            pattern,
            "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(expected, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_OnlyMatchingReportsNonRegularFallbackExhaustion()
    {
        var input = new string('a', 32);
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput(input + "\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            "-o",
            "\\(a\\|aa\\)*\\1")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Contains(
            "grep: regular expression matching failed: match limit exceeded\n",
            fileSystem.GetOutput(FileDescriptor.StdErr),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Grep_OnlyMatchingOrdersPatternFileMatchesFromLeftToRight()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/patterns.txt", "a\nb\n");
        fileSystem.AddFile("/file.txt", "ba\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            "-o",
            "-f",
            "/patterns.txt",
            "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("b\na\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_RegexPatternSetPreservesPatternLocalBackreferences()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/patterns.txt", "\\(x\\)\n\\(a\\)\\1\n");
        fileSystem.AddFile("/file.txt", "aa\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            "-f",
            "/patterns.txt",
            "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("aa\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_PerlPatternSetPreservesIndependentlyNamedCaptures()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile(
            "/patterns.txt",
            "(?<first>x)\n(?<second>a)\\k<second>\n");
        fileSystem.AddFile("/file.txt", "aa\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            "-P",
            "-f",
            "/patterns.txt",
            "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("aa\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_PerlPatternSetDoesNotAggregateBacktrackingControlVerbs()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/patterns.txt", "a(*SKIP)(*F)\na\n");
        fileSystem.AddFile("/file.txt", "a\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            "-P",
            "-f",
            "/patterns.txt",
            "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("a\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_ExtendedPatternSetDoesNotAggregateBacktrackingControlVerbs()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/patterns.txt", "a(*SKIP)(*F)\na\n");
        fileSystem.AddFile("/file.txt", "a\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            "-E",
            "-f",
            "/patterns.txt",
            "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("a\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_RegexOnlyMatchingGrowsItsCandidateHeapFromActualMatches()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/patterns.txt", "a\nb\nc\nd\ne\nf\ng\nh\ni\nj\n");
        fileSystem.AddFile("/file.txt", "jihgfedcba\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            "-o",
            "-f",
            "/patterns.txt",
            "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("j\ni\nh\ng\nf\ne\nd\nc\nb\na\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_FixedOnlyMatchingPrefersTheLongestPatternAtTheSamePosition()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/patterns.txt", "a\naa\n");
        fileSystem.AddFile("/file.txt", "aa\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            "-oF",
            "-f",
            "/patterns.txt",
            "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("aa\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_FixedOnlyMatchingDoesNotRescanAbsentPatternsForEveryMatch()
    {
        const string repeatedPattern = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/patterns.txt", repeatedPattern + "\nz\n");
        fileSystem.AddFile("/file.txt", new string('a', 256 * 1024) + "\n");
        var invocation = new CommandInvocation(
            "grep",
            [ShellValue.FromText("-oF"), ShellValue.FromText("-f"), ShellValue.FromText("/patterns.txt"), ShellValue.FromText("/file.txt")],
            currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
    }

    [Fact]
    public async Task Grep_FixedOnlyMatchingPreservesBufferedMatchesAfterALongGap()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/patterns.txt", "abcdefgh\nx\n");
        fileSystem.AddFile("/file.txt", new string('a', 32) + "xx\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            "-Fo",
            "-f",
            "/patterns.txt",
            "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("x\nx\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_MaxCountZeroStopsBeforeOpeningInput()
    {
        var fileSystem = new MockFileSystem();
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            "-Fm0",
            "match",
            "/missing.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Grep_FixedOnlyMatchingRetainsSuffixBehindAnOverlappingMatch()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/patterns.txt", "ab\nbcd\ncd\nzzzzzzzzzz\n");
        fileSystem.AddFile("/file.txt", "abcd\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            "-Fo",
            "-f",
            "/patterns.txt",
            "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("ab\ncd\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_FixedOnlyMatchingScalesOnALongNearMiss()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", new string('a', 80_000) + "b\n");
        var invocation = new CommandInvocation(
            "grep",
            [ShellValue.FromText("-Fo"), ShellValue.FromText(new string('a', 40_000) + "c"), ShellValue.FromText("/file.txt")],
            currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(1, exitCode);
    }

    [Fact]
    public async Task Grep_FixedOnlyMatchingScansMatchingInputOnce()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile(
            "/patterns.txt",
            string.Concat(Enumerable.Range(0, 4095).Select(static index => $"needle-{index:D4}\n"))
            + "x\n");
        fileSystem.AddFile("/file.txt", new string('x', 256 * 1024) + "\n");
        var invocation = new CommandInvocation(
            "grep",
            [ShellValue.FromText("-Fo"), ShellValue.FromText("-f"), ShellValue.FromText("/patterns.txt"), ShellValue.FromText("/file.txt")],
            currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
    }

    [Fact]
    public async Task Grep_FixedOnlyMatchingSkipsNestedSuffixOutputs()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile(
            "/patterns.txt",
            string.Concat(Enumerable.Range(1, 1023).Select(static length => new string('a', length) + "\n"))
            + new string('a', 1023) + "b\n");
        fileSystem.AddFile("/file.txt", new string('a', 256 * 1024) + "\n");
        var invocation = new CommandInvocation(
            "grep",
            [ShellValue.FromText("-Fo"), ShellValue.FromText("-f"), ShellValue.FromText("/patterns.txt"), ShellValue.FromText("/file.txt")],
            currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
    }

    [Fact]
    public async Task Grep_FixedWordMatchSkipsImpossibleSuffixOutputs()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile(
            "/patterns.txt",
            string.Concat(Enumerable.Range(1, 1024).Select(static length => new string('a', length) + "\n")));
        fileSystem.AddFile("/file.txt", new string('a', 256 * 1024) + "\n");
        var invocation = new CommandInvocation(
            "grep",
            [ShellValue.FromText("-Fw"), ShellValue.FromText("-f"), ShellValue.FromText("/patterns.txt"), ShellValue.FromText("/file.txt")],
            currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(1, exitCode);
    }

    [Fact]
    public async Task Grep_FixedPatternSetScansTheInputOnce()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile(
            "/patterns.txt",
            string.Concat(Enumerable.Range(0, 4096).Select(static index => $"needle-{index:D4}\n")));
        fileSystem.AddFile("/file.txt", new string('x', 256 * 1024) + "\n");
        var invocation = new CommandInvocation(
            "grep",
            [ShellValue.FromText("-F"), ShellValue.FromText("-f"), ShellValue.FromText("/patterns.txt"), ShellValue.FromText("/file.txt")],
            currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(1, exitCode);
    }

    [Fact]
    public async Task Grep_RegexPatternSetAvoidsOneSubjectScanPerPattern()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile(
            "/patterns.txt",
            string.Concat(Enumerable.Range(0, 4096).Select(static index => $"needle-{index:D4}\n")));
        fileSystem.AddFile("/file.txt", new string('x', 512 * 1024) + "\n");
        var invocation = new CommandInvocation(
            "grep",
            [ShellValue.FromText("-E"), ShellValue.FromText("-f"), ShellValue.FromText("/patterns.txt"), ShellValue.FromText("/file.txt")],
            currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(1, exitCode);
    }

    [Fact]
    public async Task Grep_OnlyMatchingPreservesCarriageReturns()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("a\r\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "-Fo", "\r")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("\r\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-oE")]
    [InlineData("-oP")]
    public async Task Grep_RegexOnlyMatchingAvoidsDenseOutputMaterialization(string options)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", new string('a', 10_000) + "\n");
        var invocation = new CommandInvocation(
            "grep",
            [ShellValue.FromText(options), ShellValue.FromText("a"), ShellValue.FromText("/file.txt")],
            currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var allocatedBytes = await MeasureAllocationsAsync(tool, fileSystem, expectedExitCode: 0);

        Assert.True(
            allocatedBytes < 5 * 512 * 1024,
            $"Dense grep -o output allocated {allocatedBytes} bytes.");
    }

    [Fact]
    public async Task Grep_PosixRegexAvoidsPerLineUtf16Allocations()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile(
            "/file.txt",
            string.Concat(Enumerable.Repeat("ordinary text without the searched value\n", 40_000)));
        var baselineTool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(new CommandInvocation(
            "grep",
            [ShellValue.FromText("-F"), ShellValue.FromText("needle"), ShellValue.FromText("/file.txt")],
            currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null)));
        var regexTool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(new CommandInvocation(
            "grep",
            [ShellValue.FromText("-E"), ShellValue.FromText("needle"), ShellValue.FromText("/file.txt")],
            currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null)));

        var baselineAllocatedBytes = await MeasureAllocationsAsync(
            baselineTool,
            fileSystem,
            expectedExitCode: 1);
        var allocatedBytes = await MeasureAllocationsAsync(
            regexTool,
            fileSystem,
            expectedExitCode: 1);

        Assert.True(
            allocatedBytes < baselineAllocatedBytes + 512 * 1024,
            $"POSIX regex grep allocated {allocatedBytes} bytes versus "
            + $"the {baselineAllocatedBytes}-byte fixed-match baseline.");
    }

    [Fact]
    public async Task Grep_FixedOnlyMatchingAvoidsPerLineCursorAllocations()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", string.Concat(Enumerable.Repeat("line\n", 20_000)));
        var baselineInvocation = new CommandInvocation(
            "grep",
            [ShellValue.FromText("-F"), ShellValue.FromText("missing"), ShellValue.FromText("/file.txt")],
            currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null);
        var onlyMatchingInvocation = new CommandInvocation(
            "grep",
            [ShellValue.FromText("-oF"), ShellValue.FromText("missing"), ShellValue.FromText("/file.txt")],
            currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null);
        var baselineTool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(baselineInvocation));
        var onlyMatchingTool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(onlyMatchingInvocation));

        var baselineAllocatedBytes = await MeasureAllocationsAsync(
            baselineTool,
            fileSystem,
            expectedExitCode: 1);
        var allocatedBytes = await MeasureAllocationsAsync(
            onlyMatchingTool,
            fileSystem,
            expectedExitCode: 1);

        Assert.True(
            allocatedBytes < baselineAllocatedBytes + 512 * 1024,
            $"Line-oriented grep -o allocated {allocatedBytes} bytes versus "
            + $"the {baselineAllocatedBytes}-byte fixed-match baseline.");
    }

    [Fact]
    public async Task Grep_OnlyMatchingDoesNotReserveABatchBufferPerFile()
    {
        const int fileCount = 256;
        var fileSystem = new MockFileSystem();
        var paths = new string[fileCount];
        for (var index = 0; index < paths.Length; index++)
        {
            paths[index] = $"/file-{index}.txt";
            fileSystem.AddFile(paths[index], "a\n");
        }

        var baselineArguments = new[] { "-F", "a" }.Concat(paths).ToArray();
        var onlyMatchingArguments = new[] { "-oF", "a" }.Concat(paths).ToArray();
        var baselineTool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(new CommandInvocation(
            "grep",
            baselineArguments.Select(ShellValue.FromText).ToArray(),
            currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null)));
        var onlyMatchingTool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(new CommandInvocation(
            "grep",
            onlyMatchingArguments.Select(ShellValue.FromText).ToArray(),
            currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null)));

        var baselineAllocatedBytes = await MeasureAllocationsAsync(
            baselineTool,
            fileSystem,
            expectedExitCode: 0);
        var allocatedBytes = await MeasureAllocationsAsync(
            onlyMatchingTool,
            fileSystem,
            expectedExitCode: 0);

        Assert.True(
            allocatedBytes < baselineAllocatedBytes + 2 * 1024 * 1024,
            $"Multi-file grep -o allocated {allocatedBytes} bytes versus "
            + $"the {baselineAllocatedBytes}-byte fixed-match baseline.");
    }

    [Fact]
    public async Task Grep_BeforeContextDoesNotReserveTheUserSpecifiedCapacity()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "match\n");
        var invocation = new CommandInvocation(
            "grep",
            [ShellValue.FromText("-B1000000"), ShellValue.FromText("match"), ShellValue.FromText("/file.txt")],
            currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var allocatedBytes = await MeasureAllocationsAsync(tool, fileSystem, expectedExitCode: 0);

        Assert.True(
            allocatedBytes < 2 * 1024 * 1024,
            $"Large grep before-context capacity allocated {allocatedBytes} bytes.");
    }

    [Fact]
    public async Task Grep_CountDoesNotRetainUnusedBeforeContextLines()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", string.Concat(Enumerable.Repeat("a\n", 50_000)));
        var baselineInvocation = new CommandInvocation(
            "grep",
            [ShellValue.FromText("-c"), ShellValue.FromText("z"), ShellValue.FromText("/file.txt")],
            currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null);
        var contextInvocation = new CommandInvocation(
            "grep",
            [ShellValue.FromText("-c"), ShellValue.FromText("-B1000000"), ShellValue.FromText("z"), ShellValue.FromText("/file.txt")],
            currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null);
        var baselineTool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(baselineInvocation));
        var contextTool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(contextInvocation));

        var baselineAllocatedBytes = await MeasureAllocationsAsync(
            baselineTool,
            fileSystem,
            expectedExitCode: 1);
        var allocatedBytes = await MeasureAllocationsAsync(
            contextTool,
            fileSystem,
            expectedExitCode: 1);

        Assert.True(
            allocatedBytes < baselineAllocatedBytes + 512 * 1024,
            $"Unused grep context retention allocated {allocatedBytes} bytes versus "
            + $"the {baselineAllocatedBytes}-byte count baseline.");
    }

    [Fact]
    public async Task Grep_OnlyMatchingWritesLargeMatchesWithoutRetainingThemInTheBatchBuffer()
    {
        var fileSystem = new MockFileSystem();
        var match = new string('a', 40 * 1024);
        fileSystem.AddFile("/file.txt", match + "\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep",
            "-HonF",
            match,
            "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(
            "/file.txt:1:" + match + "\n",
            fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_OnlyMatchingDoesNotCopyLargeMatchesIntoAContiguousOutputBuffer()
    {
        // Count with the same native pattern without formatting a copy of the whole record.
        const string Pattern = "a+(?C1)";
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/large.txt", new string('a', 8 * 1024 * 1024) + "\n");
        var baselineTool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(new CommandInvocation(
            "grep",
            [ShellValue.FromText("-Pc"), ShellValue.FromText(Pattern), ShellValue.FromText("/large.txt")],
            currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null)));
        var onlyMatchingTool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(new CommandInvocation(
            "grep",
            [ShellValue.FromText("-Po"), ShellValue.FromText(Pattern), ShellValue.FromText("/large.txt")],
            currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null)));

        var baselineAllocatedBytes = await MeasureAllocationsAsync(
            baselineTool,
            fileSystem,
            expectedExitCode: 0);
        var allocatedBytes = await MeasureAllocationsAsync(
            onlyMatchingTool,
            fileSystem,
            expectedExitCode: 0);

        Assert.True(
            allocatedBytes < baselineAllocatedBytes + 4 * 1024 * 1024,
            $"Large grep -o output allocated {allocatedBytes} bytes versus "
            + $"the {baselineAllocatedBytes}-byte regular-output baseline.");
    }

    [Fact]
    public async Task Grep_PrefixedUnterminatedLineAvoidsAnIntermediateLineCopy()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/large.txt", new string('a', 8 * 1024 * 1024));
        var baselineInvocation = new CommandInvocation(
            "grep",
            [ShellValue.FromText("-F"), ShellValue.FromText("a"), ShellValue.FromText("/large.txt")],
            currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null);
        var prefixedInvocation = new CommandInvocation(
            "grep",
            [ShellValue.FromText("-HF"), ShellValue.FromText("a"), ShellValue.FromText("/large.txt")],
            currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null);
        var baselineTool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(baselineInvocation));
        var prefixedTool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(prefixedInvocation));

        var baselineAllocatedBytes = await MeasureAllocationsAsync(
            baselineTool,
            fileSystem,
            expectedExitCode: 0);
        var allocatedBytes = await MeasureAllocationsAsync(
            prefixedTool,
            fileSystem,
            expectedExitCode: 0);

        Assert.True(
            allocatedBytes < baselineAllocatedBytes + 2 * 1024 * 1024,
            $"Prefixed unterminated grep output allocated {allocatedBytes} bytes versus "
            + $"the {baselineAllocatedBytes}-byte unprefixed baseline.");
    }

    [Theory]
    [InlineData("-oE")]
    [InlineData("-oP")]
    public async Task Grep_RegexOnlyMatchingScalesOnDenseLines(string options)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", new string('a', 256 * 1024) + "\n");
        var invocation = new CommandInvocation(
            "grep",
            [ShellValue.FromText(options), ShellValue.FromText("a"), ShellValue.FromText("/file.txt")],
            currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
    }

    [Fact]
    public async Task Grep_PerlOnlyMatchingScansDenseMalformedRecordsWithoutJit()
    {
        const int MatchCount = 256 * 1024;
        var bytesWritten = 0;
        var fileSystem = new MockFileSystem
        {
            BeforeAppend = (descriptor, bytes, _) =>
            {
                if (descriptor.IsDevNull)
                    bytesWritten += bytes.Length;
            }
        };
        var input = new byte[MatchCount + 2];
        input.AsSpan().Fill((byte)'a');
        input[0] = 0xff;
        input[^1] = (byte)'\n';
        fileSystem.SetStandardInputBytes(input);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(new CommandInvocation(
            "grep",
            [ShellValue.FromText("-aPo"), ShellValue.FromText("(*NO_JIT).")],
            currentDirectory: ShellPath.Root, [], stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null)));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, cancellation.Token));
        Assert.Equal(2 * MatchCount, bytesWritten);
    }

    [Fact]
    public async Task Grep_OnlyMatchingStreamsPrefixedOutputBeyondTheBuilderLimit()
    {
        var fileSystem = new MockFileSystem
        {
            MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes)
        };
        var content = new byte[(64 * 1024 * 1024) + 1];
        content.AsSpan().Fill((byte)'a');
        content[^1] = (byte)'\n';
        fileSystem.AddFile("/large.txt", content);
        var invocation = new CommandInvocation(
            "grep",
            [ShellValue.FromText("-HnPIo"), ShellValue.FromText("a+"), ShellValue.FromText("/large.txt")],
            currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var allocatedBytes = await MeasureAllocationsAsync(tool, fileSystem, expectedExitCode: 0);

        // Include split-record growth while excluding another full-sized output materialization.
        Assert.True(
            allocatedBytes < 384L * 1024 * 1024,
            $"Oversized grep -o output allocated {allocatedBytes} bytes.");
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    private static async Task<long> MeasureAllocationsAsync(
        IShellTool tool,
        MockFileSystem fileSystem,
        int expectedExitCode)
    {
        var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);
        var allocatedBytes = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
        Assert.Equal(expectedExitCode, exitCode);
        return allocatedBytes;
    }

    private static CommandInvocation BuildInvocation(string command, params string[] arguments)
    {
        return new CommandInvocation(command, [.. arguments.Select(ShellValue.FromText)], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
    }
}
