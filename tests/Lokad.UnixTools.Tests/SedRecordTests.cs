using System.Diagnostics.CodeAnalysis;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class SedRecordTests
{
    [Theory]
    [InlineData("/key/p", "key key\nkey")]
    [InlineData("s/key/new/gp", "new new\nnew")]
    [InlineData("s/key/new/gip", "new new\nnew\nnew")]
    public Task LiteralFiltersRespectCaseAndFinalRecord(string script, string expected) =>
        CheckAsync("key key\nKEY\nother\nkey", expected, "-n", script);

    [Theory]
    [InlineData("y/a/b/;p", "abc", "bbc")]
    [InlineData("y/ab/ba/;p", "ab\n", "ba\n")]
    [InlineData("y;ab;xy;;p", "baa\n", "yxx\n")]
    [InlineData(@"y/a\/;/zXy/;p", "a/;\n", "zXy\n")]
    [InlineData(@"y/\x61\t/\o101\d66/;p", "a\t\n", "AB\n")]
    [InlineData("y/αa/β😄/;p", "aaα\n", "😄😄β\n")]
    [InlineData("y/aa/bc/;p", "a", "b")]
    [InlineData(@"N;y/\n/:/;p", "a\nb\n", "a:b\n")]
    [InlineData("2y/a/b/;p", "a\na\n", "a\nb\n")]
    public Task TransliterationUsesCharacterPairsAndDoesNotCascade(string script, string input, string expected) =>
        CheckAsync(input, expected, "-n", script);

    [Theory]
    [InlineData(UnixRegexTextMode.Bytes, 99)]
    [InlineData(UnixRegexTextMode.Utf8, 98)]
    public async Task TranslationPreservesUnmappedMalformedBytesWithoutAProvider(UnixRegexTextMode mode, byte expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/input", new byte[] { 0xff, 97, 0x80, 10 });
        var tool = Assert.IsType<Sed>(Sed.TryParse(BuildInvocation("sed", @"y/aa\x80/bcX/", "input"), null, mode));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(new byte[] { 0xff, expected, 88, 10 }, host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("y/ab/c/")]
    [InlineData("y/a/b")]
    [InlineData("y/é/ab/")]
    public async Task BadTranslationIsRejectedBeforeEditing(string script)
    {
        var host = new MockFileSystem();
        host.AddFile("/input", "unchanged");
        var tool = Assert.IsType<Sed>(Sed.TryParse(BuildInvocation("sed", "-i", script, "input")));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("transliteration", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("unchanged", host.ReadFile("/input"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("F", "./a\nb\n")]
    [InlineData("F;N;F", "./a\nb\n")]
    [InlineData("F;n;F", "./a\nb\n")]
    [InlineData("$!F", "b\n")]
    public async Task FileNameUsesTheActiveInputIncludingLastLineLookahead(string script, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "1");
        host.AddFile("/b", "2");
        var tool = Assert.IsType<Sed>(Sed.TryParse(BuildInvocation("sed", "-n", script, "./a", "b")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("abcde\n", "abc\\\nde$\n", "-nl4", "l")]
    [InlineData("abcde\n", "abc\\\nde$\n", "-n", "-l2", "--line-length=4", "l")]
    [InlineData("abcde\n", "abcde$\n", "-n", "-l2", "-l", "0", "l")]
    [InlineData("abcde\n", "abc\\\nde$\n", "-n", "-l2", "l 4")]
    [InlineData("α\t\n", "\\316\\\n\\261\\\n\\t$\n", "-n", "l5")]
    [InlineData("abc\t\0", "abc\\\0\\t$\0", "-znl4", "l")]
    [InlineData("abc\0d", "/input\0/input\0", "-zn", "F")]
    public Task ListWrapsWithoutSplittingEscapesAndHonorsRecordSeparators(string input, string expected,
        params string[] arguments) => CheckAsync(input, expected, arguments);

    [Fact]
    public Task DefaultListWidthReservesTheLastColumnForContinuation() =>
        CheckAsync(new string('x', 70), new string('x', 69) + "\\\nx$\n", "-n", "l");

    [Theory]
    [InlineData("1,/a/p", "a\nb\na\n")]
    [InlineData("0,/a/p", "a\n")]
    [InlineData("/a/,/a/p", "a\nb\na\n")]
    [InlineData("2~2p", "b\nc\ne\n")]
    [InlineData("0~2=", "2\n4\n6\n")]
    [InlineData("1~2,/a/p", "a\nb\na\nd\ne\n")]
    [InlineData("2~0p", "b\n")]
    [InlineData("2,~2=", "2\n3\n4\n")]
    [InlineData("1,+2p", "a\nb\na\n")]
    [InlineData("/a/,+1p", "a\nb\na\nc\n")]
    [InlineData("4,+0p", "c\n")]
    [InlineData("4,2p", "c\n")]
    [InlineData("5,+9223372036854775807=", "5\n6\n")]
    [InlineData("4294967297=", "")]
    [InlineData("N;=", "2\n4\n6\n")]
    public Task RangeAndRecordNumber(string script, string expected) =>
        CheckAsync("a\nb\na\nc\nd\ne\n", expected, "-n", script);

    [Theory]
    [InlineData("s/a*/X/g", "a\nabb\naaa\naababc\n\n", "X\nXbXbX\nX\nXbXbXcX\nX\n")]
    [InlineData("s/a*/X/2g", "a\nabb\naaa\naababc\n\n", "a\nabXbX\naaa\naabXbXcX\n\n")]
    [InlineData("s/a*/X/2", "a\nabb\naaa\naababc\n\n", "a\nabXb\naaa\naabXbc\n\n")]
    [InlineData("s/a/X/g2", "a\naaa\naa", "a\naXX\naX")]
    [InlineData(@"s/\(a\)/[\1]/2", "aba\n", "ab[a]\n")]
    [InlineData("s/a/X/2p;t;d", "a\naa\n", "aX\naX\n")]
    public Task OccurrenceIsCountedPerPatternSpace(string script, string input, string expected) =>
        CheckAsync(input, expected, script);

    [Theory]
    [InlineData("s/a|aa/X/g", "aaa\n", "XX\n")]
    [InlineData(@"s/(a)|(aa)/[\1][\2]/g", "zaaa\n", "z[][aa][a][]\n")]
    [InlineData("s/(|a)/X/g", "ab\n", "XbX\n")]
    public Task ExtendedAlternativesUseLongestMatch(string script, string input, string expected) =>
        CheckAsync(input, expected, "-E", script);

    [Theory]
    [InlineData("s/a/x/ii", "x\nb\nx\nB\n")]
    [InlineData("s/a/x/II", "x\nb\nx\nB\n")]
    [InlineData(@"s/\(a\)/[\1]/giI", "[A]\nb\n[a]\nB\n")]
    [InlineData("s/a/x/;s/a/y/I", "y\nb\nx\nB\n")]
    [InlineData("s/a/&/I;s/a/y/", "A\nb\ny\nB\n")]
    [InlineData("/a/II,/b/Id", "")]
    [InlineData("/a/I!d", "A\na\n")]
    public Task CaseInsensitiveAddressesAndSubstitutions(string script, string expected) =>
        CheckAsync("A\nb\na\nB\n", expected, script);

    [Theory]
    [InlineData("s/a/b/i", "case-insensitive")]
    [InlineData("/a/Ip", "case-insensitive")]
    [InlineData("s/a/b/m", "multiline")]
    [InlineData("/a/Mp", "multiline")]
    public async Task ModifiersRequireProviderSupportBeforeEditing(string script, string capability)
    {
        var host = new MockFileSystem();
        host.AddFile("/input", "A");
        var tool = Assert.IsType<Sed>(Sed.TryParse(BuildInvocation("sed", "-i", script, "input"), new SensitiveOnly()));
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains(capability, host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.ResolutionBatches);
        Assert.Equal("A", host.ReadFile("/input"));
    }

    private sealed class SensitiveOnly : IUnixRegexEngine
    {
        public bool TryCompile(ReadOnlySpan<byte> pattern, UnixRegexSyntax syntax, UnixRegexTextMode textMode,
            bool dotMatchesNewline, IMemoryBudget memoryBudget, CancellationToken cancellationToken,
            [NotNullWhen(true)] out IUnixCompiledRegex? compiledPattern) =>
            throw new InvalidOperationException("Unexpected case-sensitive fallback");
    }

    [Theory]
    [InlineData("s/a/x/0")]
    [InlineData("s/a/x/gg")]
    [InlineData("s/a/x/pp")]
    [InlineData("s/a/x/2g3")]
    [InlineData("0p")]
    [InlineData("0,3p")]
    [InlineData("2,+p")]
    [InlineData("2~p")]
    public async Task InvalidScriptCannotStartAnEdit(string script)
    {
        var host = new MockFileSystem();
        host.AddFile("/input", "unchanged");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-i", script, "/input")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.NotEmpty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.ResolutionBatches);
        Assert.Equal("unchanged", host.ReadFile("/input"));
    }

    [Theory]
    [InlineData("N;P", "a\nb\0")]
    [InlineData("N;l", "a\\nb\\000cd$\0")]
    [InlineData("p", "a\nb\0cd\0z")]
    [InlineData("1,+1=", "1\0" + "2\0")]
    [InlineData("s/b/B/p", "a\nB\0")]
    [InlineData("1iX", "X\0")]
    [InlineData("1cX", "X\0")]
    [InlineData("1aX", "X\n")]
    public Task NulRecordsKeepEmbeddedNewlines(string script, string expected) =>
        CheckAsync("a\nb\0cd\0z", expected, "-nz", "--null-data", script);

    [Theory]
    [InlineData("h;G", "a\na\nb\nb")]
    [InlineData("H;g", "\na\n\na\nb")]
    [InlineData("g", "\n\n")]
    [InlineData("x", "\na\n")]
    [InlineData("1h;2G", "a\nb\na\n")]
    [InlineData("1h;2H;2g", "a\na\nb")]
    [InlineData("1h;2x;2G", "a\na\nb")]
    [InlineData("h;z;G", "\na\n\nb")]
    [InlineData("s/a/A/;x;G", "\nA\nA\nb")]
    [InlineData("1h;2s/b/B/;2G", "a\nB\na\n")]
    public Task HoldSpaceRetainsTheFinalTerminator(string script, string expected) =>
        CheckAsync("a\nb", expected, script);

    [Fact]
    public Task NulHoldSpaceUsesRecordSeparator() =>
        CheckAsync("a\nb\0c", "a\nb\0a\nb\0c\0c", "-z", "h;G");

    [Theory]
    [InlineData(false, "\nab\nba\ncd\n")]
    [InlineData(true, "\nab\n\ncd\n")]
    public async Task HoldSpaceIsSharedUnlessInputsAreSeparate(bool separate, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "ab\nba\n");
        host.AddFile("/b", "cd\ndc\n");
        string[] options = separate ? ["-s"] : [];
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", [.. options, "x", "a", "b"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task RepeatedHoldAppendsReleaseMemoryOnCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var files = new MockFileSystem();
        files.AddFile("/input", "a\n");
        var budget = new Hosting.Memory.MemoryGovernor(1024 * 1024);
        var host = new TestOperationVisitor([])
        {
            FileHost = files,
            MemoryBudget = budget,
            BeforeAppend = (_, _) => cancellation.Cancel()
        };
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", ":a;H;p;ba", "/input")));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, cancellation.Token));
        Assert.Equal(0, budget.ReservedBytes);
        Assert.Equal(0, files.OpenFileCount);
    }

    [Fact]
    public async Task GrowingHoldSpaceIsAdmittedAndReleased()
    {
        var budget = new Hosting.Memory.MemoryGovernor(256 * 1024);
        var host = new MockFileSystem { MemoryBudget = budget };
        host.AddFile("/input", string.Concat(Enumerable.Repeat(new string('x', 8192) + "\n", 64)));
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", "H", "/input")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("memory budget exhausted", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal(0, budget.ReservedBytes);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("1p", "ab\ncd\n")]
    [InlineData("$p", "ba\ndc")]
    [InlineData("1,2p", "ab\nba\ncd\ndc")]
    [InlineData("N;p", "ab\nba\ncd\ndc")]
    [InlineData("2N;p", "ab\ncd\n")]
    public async Task SeparateInputsRestartNumberingAndRanges(string script, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "ab\nba");
        host.AddFile("/b", "cd\ndc");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-nss", "--separate", script, "a", "b")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("red\n", "red\n", 0, "-n", "1p", "-")]
    [InlineData("red\n", "red\nblue\n", 1, "-n", "N;p", "-", "b")]
    [InlineData("red\n", "blue\nred\n", 1, "-n", "N;p", "b", "-")]
    [InlineData("red\n", "red\n", 1, "-n", "$p", "-", "empty")]
    [InlineData("s/l/L/\n", "bLue\n", 1, "-f", "-", "b")]
    public async Task DashBorrowsStandardInput(string input, string expected, int owned, params string[] arguments)
    {
        var files = new MockFileSystem();
        files.AddFile("/b", "blue\n");
        files.AddFile("/empty", "");
        files.SetStandardInput(input);
        var host = new TestOperationVisitor([]) { FileHost = files };
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", arguments)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, files.GetOutput(FileDescriptor.StdOut));
        Assert.DoesNotContain(FileDescriptor.StdIn, host.ClosedDescriptors);
        Assert.Equal(owned, host.ClosedDescriptors.Count);
        Assert.Equal(0, files.OpenFileCount);
    }

    [Theory]
    [InlineData("-n", "p", "red\n")]
    [InlineData("-n", "q7", "")]
    [InlineData("-i", "s/red/blue/", "")]
    public async Task UnreadableOperandSetsStatusEvenAfterASelectedQuit(string mode, string script, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/input", "red\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", mode, script, "missing", "input")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("missing", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(mode == "-i" ? "blue\n" : "red\n", host.ReadFile("/input"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task InPlaceNeedsAnOperand()
    {
        var host = new MockFileSystem();
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-i", "p")));

        Assert.Equal(4, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("requires at least one input file", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.ResolutionBatches);
    }

    [Fact]
    public async Task InPlaceDashIsALiteralFile()
    {
        var files = new MockFileSystem();
        files.AddFile("/-", "one\0two\0");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-zi", "1d", "-")));

        Assert.Equal(0, await tool.ExecuteAsync(files, CancellationToken.None));
        Assert.Equal("two\0", files.ReadFile("/-"));
        Assert.Equal(0, files.OpenFileCount);
    }

    private static async Task CheckAsync(string input, string expected, params string[] arguments)
    {
        var host = new MockFileSystem();
        host.AddFile("/input", input);
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", [.. arguments, "/input"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }
}
