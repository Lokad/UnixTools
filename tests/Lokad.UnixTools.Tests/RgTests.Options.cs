using Lokad.UnixTools.Hosting.Memory;
using Lokad.ContentAddr;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tools.Rg;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    [Theory]
    [InlineData("--help")]
    [InlineData("--help", "-m", "invalid", "-E", "invalid", "-f", "/missing")]
    public async Task Rg_HelpDescribesSupportedOptionsWithoutReadingInputs(params string[] arguments)
    {
        var host = new MockFileSystem
        {
            BeforeGetPathInfo = _ => Assert.Fail("Help must not inspect paths."),
            BeforeListDirectory = _ => Assert.Fail("Help must not list directories."),
            BeforeRead = () => Assert.Fail("Help must not read inputs.")
        };
        var tool = Assert.IsType<TextToolHelp>(SearchTestTools.ParseRg(BuildInvocation("rg", arguments)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        var output = host.GetOutput(FileDescriptor.StdOut);
        Assert.StartsWith("Usage: rg ", output);
        Assert.Contains("--regexp", output);
        Assert.Contains("--file", output);
        Assert.Contains("--search-zip", output);
        Assert.Contains("gzip-compressed (.gz)", output);
        Assert.Contains("--help", output);
        Assert.Contains("all positional arguments are search paths", output);
        Assert.DoesNotContain('\r', output);
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.ReadDescriptors);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rg_ExplicitPatternsBoundEncodedBytesAndCount(bool tooMany)
    {
        var pattern = tooMany ? "" : new string('λ', SearchPatternLoader.MaximumBytes / 4 + 1);
        var count = tooMany ? SearchPatternLoader.MaximumCount + 1 : 2;
        var arguments = Enumerable.Repeat(new[] { "-e", pattern }, count).SelectMany(pair => pair).ToArray();
        var host = new MockFileSystem();
        var tool = Assert.IsType<Error>(SearchTestTools.ParseRg(BuildInvocation("rg", arguments)));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("rg: patterns exceed the limit of 1MiB or 4096 patterns\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.ReadDescriptors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rg_ExplicitPatternsShareLimitsWithPatternFiles(bool tooMany)
    {
        var pattern = tooMany ? "" : new string('λ', SearchPatternLoader.MaximumBytes / 2);
        var count = tooMany ? SearchPatternLoader.MaximumCount : 1;
        var arguments = Enumerable.Repeat(new[] { "-e", pattern }, count).SelectMany(pair => pair)
            .Concat(["-f", "/patterns"]).ToArray();
        var host = new MockFileSystem();
        host.AddFile("/patterns", "x\n");
        host.SetStandardInput("x\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", arguments)));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("rg: patterns exceed the limit of 1MiB or 4096 patterns\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.DoesNotContain(FileDescriptor.StdIn, host.ReadDescriptors);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-n", "tab.*region|region.*tab|show tabs|show tile.*General")]
    [InlineData("-Pn", "tab.*region|region.*tab|show tabs|show tile.*General")]
    [InlineData("-Un", "tab.*region|region.*tab|show tabs|show tile.*General")]
    [InlineData("-UPn", "tab.*region|region.*tab|show tabs|show tile.*General")]
    [InlineData("-Pn", "(*NO_JIT)tab.*region|region.*tab|show tabs|show tile.*General")]
    [InlineData("-Pn", "(tab){1,2}.*region|region.*tab|show tabs|show tile.*General")]
    public async Task Rg_SearchesLongLinesAndContinuesToLaterMatches(string options, string pattern)
    {
        await using var fileSystem = new RgTestHost();
        var prefix = "<table>" + new string('x', 200_000);
        var matchingLine = prefix + "region</table>";
        await fileSystem.AddFileAsync("/docs/search.md", prefix + "</table>\nshow tabs\n");
        await fileSystem.AddFileAsync("/docs/nested/table.md", matchingLine + "\n");
        await fileSystem.AddFileAsync("/docs/no-match.md", prefix + "</table>\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", options, pattern, "/docs", "-g", "*.md")));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, cancellation.Token));
        Assert.Equal(
            new[] { "/docs/search.md:2:show tabs", "/docs/nested/table.md:1:" + matchingLine }.Order(StringComparer.Ordinal),
            fileSystem.GetOutput(FileDescriptor.StdOut).Split('\n', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_BoundsBacktrackingOnLongLines()
    {
        await using var fileSystem = new RgTestHost();
        fileSystem.Host.SetStandardInput(System.Text.Encoding.UTF8.GetBytes(new string('a', 200_000) + "!\n"));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-P", "^(a+)+$", "-")));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        Assert.Equal(2, await tool.ExecuteAsync(fileSystem.Host, cancellation.Token));
        Assert.Contains("regex matching failed", fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-UPc", "^(a+)+$|!")]
    [InlineData("-Uc", "^(a+)+$|!")]
    [InlineData("-UPc", "(*NO_JIT)^(a+)+$|!")]
    [InlineData("-UPc", "^(a+){2,}$|!")]
    public async Task Rg_UnvisitedMultilineSuffixDoesNotFundBacktracking(string options, string pattern)
    {
        await using var fileSystem = new RgTestHost();
        // The expensive branch can finish under an allowance based on the suffix's
        // size, then match '!'. Those unvisited bytes must not fund that work.
        fileSystem.Host.SetStandardInput(System.Text.Encoding.UTF8.GetBytes(
            new string('a', 20) + "!\n" + new string('x', 1_000_000) + "\n"));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", options, pattern, "-")));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        Assert.Equal(2, await tool.ExecuteAsync(fileSystem.Host, cancellation.Token));
        Assert.Equal("rg: regex matching failed: match limit exceeded\n", fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-c", @"a\b", "!\n", 0, "1\n")]
    [InlineData("-Uc", @"a\b", "!\n", 0, "1\n")]
    [InlineData("-c", @"\ba\b", "!\n", 1, "")]
    [InlineData("-Uc", @"\ba\b", "!\na\n", 0, "1\n")]
    public async Task Rg_WordBoundarySearchesScaleWithLongLines(
        string options, string pattern, string suffix, int exitCode, string expected)
    {
        await using var fileSystem = new RgTestHost();
        fileSystem.Host.SetStandardInput(System.Text.Encoding.UTF8.GetBytes(new string('a', 200_000) + suffix));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", options, pattern, "-")));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        Assert.Equal(exitCode, await tool.ExecuteAsync(fileSystem.Host, cancellation.Token));
        Assert.Equal(expected, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_MultilineRecountsDisjointRangesWithoutRevalidatingInput()
    {
        await using var fileSystem = new RgTestHost();
        fileSystem.Host.SetStandardInput(System.Text.Encoding.UTF8.GetBytes(
            string.Concat(Enumerable.Repeat("é\n\n", 160_000))));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-UPc", "(*NO_JIT)é", "-")));
        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Equal("160000\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-UFwvq", false, "skip\n", "")]
    [InlineData("-UFwvq", true, "skip\n", "")]
    [InlineData("-UFwvl", false, "skip\n", "<stdin>\n")]
    [InlineData("-UFwvl", true, "skip\n", "<stdin>\n")]
    [InlineData("-UFwc -m 1", false, "z\n", "1\n")]
    [InlineData("-UFwc -m 1", true, "z\n", "1\n")]
    public async Task Rg_FixedMultilineStopsScanningAfterSelectedLines(
        string arguments, bool emptyPattern, string prefix, string expected)
    {
        await using var fileSystem = new RgTestHost();
        var patterns = (emptyPattern ? "\n" : "") + "z\n"
            + string.Join('\n', Enumerable.Range(1, 512).Select(length => new string('a', length))) + "\n";
        await fileSystem.AddFileAsync("/patterns", patterns);
        fileSystem.Host.SetStandardInput(System.Text.Encoding.UTF8.GetBytes(
            prefix + new string('a', 4_000_000) + "\n"));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            [.. arguments.Split(' '), "-f", "/patterns", "-"])));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, cancellation.Token));
        Assert.Equal(expected, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("\\G.")]
    [InlineData("(*NO_JIT)\\G.")]
    public async Task Rg_InvertedMultilineDoesNotRevalidateEveryUnicodeSuffix(string pattern)
    {
        await using var fileSystem = new RgTestHost();
        fileSystem.Host.SetStandardInput(System.Text.Encoding.UTF8.GetBytes(
            string.Concat(Enumerable.Repeat("é\n", 160_000))));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-UPvc", pattern, "-")));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        Assert.Equal(1, await tool.ExecuteAsync(fileSystem.Host, cancellation.Token));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_InvertedInterpretedSearchAcceptsMalformedBytesAfterLineFeed()
    {
        await using var fileSystem = new RgTestHost();
        byte[] content = [.. "é\n"u8, 0x80, .. "b\n"u8];
        fileSystem.Host.SetStandardInput(content);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-aUPvc", "(*NO_JIT).", "-")));

        Assert.Equal(1, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("(*NO_JIT)a*", false)]
    [InlineData("(*NO_JIT)a*", true)]
    [InlineData("(?(?=a)a*|b*)", false)]
    public async Task Rg_InterpretedEmptyMatchesRejectPartialUtf8Offsets(string pattern, bool malformed)
    {
        await using var fileSystem = new RgTestHost();
        byte[] content = malformed ? [.. "é"u8, 0xff, (byte)'\n'] : "é\n"u8.ToArray();
        fileSystem.Host.SetStandardInput(content);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-UPco", pattern, "-")));

        Assert.Equal(2, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Contains("empty matches within UTF-8 characters require JIT compilation", fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-Fwc", "")]
    [InlineData("-Fwo", "z ")]
    public async Task Rg_CancelsWordMatchingWithinOneLine(string arguments, string prefix)
    {
        using var cancellation = new CancellationTokenSource();
        var governor = new MemoryGovernor(TestMemoryBudget.TextToolBytes);
        var host = new MockFileSystem { MemoryBudget = governor };
        host.SetStandardInput(prefix + new string('a', 16_384) + "\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", arguments,
            "-e", "", "-e", "z", "-e", "a", "-")));
        var progress = new List<int>();

        using (var budget = new Rg.SearchBudget(governor))
        {
            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => tool.ExecuteAsync(host, budget, offset =>
                {
                    progress.Add(offset);
                    cancellation.Cancel();
                }, cancellation.Token));
            Assert.Equal(cancellation.Token, error.CancellationToken);
        }

        Assert.InRange(Assert.Single(progress), 1, 16_383);
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Theory]
    [InlineData("rg")]
    [InlineData("grep")]
    public async Task CancelledZeroLimitSearchDoesNotReadInput(string command)
    {
        var host = new MockFileSystem();
        var invocation = BuildInvocation(command, "-Fm0", "abc", "-");
        var tool = command == "rg" ? SearchTestTools.ParseRg(invocation) : SearchTestTools.ParseGrep(invocation);
        Assert.NotNull(tool);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => tool.ExecuteAsync(host, new CancellationToken(canceled: true)));

        Assert.Equal(0, host.ReadCallCount);
    }

    [Theory]
    [InlineData("-co", ".", false, "160000\n")]
    [InlineData("-Uco", ".", false, "160000\n")]
    [InlineData("-UPco", ".", false, "160000\n")]
    [InlineData("-UPco", "(*NO_JIT).", false, "160000\n")]
    [InlineData("-Uco", "a*", false, "320001\n")]
    [InlineData("-aco", ".", true, "160000\n")]
    [InlineData("-aUco", ".", true, "160000\n")]
    [InlineData("-aUPco", ".", true, "160000\n")]
    [InlineData("-aUco", "a*", true, "320002\n")]
    public async Task Rg_RegexCountsDoNotRevalidateEveryUnicodeSuffix(
        string arguments, string pattern, bool malformed, string expected)
    {
        await using var fileSystem = new RgTestHost();
        var content = System.Text.Encoding.UTF8.GetBytes(new string('é', 160_000) + "\n");
        if (malformed)
            content = [.. content.AsSpan(0, content.Length - 1), 0xff, (byte)'\n'];
        fileSystem.Host.SetStandardInput(content);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", arguments, pattern, "-")));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, cancellation.Token));
        Assert.Equal(expected, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-aUPco", "(*NO_JIT).", 160_000, 1)]
    [InlineData("-aUPco", "(?(?=é).|.)", 160_000, 1)]
    [InlineData("-aPco", "(*NO_JIT).", 8_000, 8)]
    public async Task Rg_MalformedUtf8BoundsInterpretedValidation(
        string arguments, string pattern, int lineLength, int lineCount)
    {
        await using var fileSystem = new RgTestHost();
        byte[] line = [.. System.Text.Encoding.UTF8.GetBytes(new string('é', lineLength)), 0xff, (byte)'\n'];
        fileSystem.Host.SetStandardInput(Enumerable.Repeat(line, lineCount).SelectMany(bytes => bytes).ToArray());
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", arguments, pattern, "-")));

        // Assert the validation-work limit itself; a wall-clock deadline races it on busy CI workers.
        Assert.Equal(2, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Contains("regex UTF-8 validation exceeds 512MiB", fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-Fwco")]
    [InlineData("-UFwico")]
    public async Task Rg_EmptyWordSearchDoesNotRescanUnicodeInput(string arguments)
    {
        await using var fileSystem = new RgTestHost();
        fileSystem.Host.SetStandardInput(System.Text.Encoding.UTF8.GetBytes(new string('é', 160_000) + "\n"));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", arguments, "", "-")));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        Assert.Equal(1, await tool.ExecuteAsync(fileSystem.Host, cancellation.Token));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-Uq")]
    [InlineData("-UPq")]
    public async Task Rg_DotStarSearchDoesNotRetryEveryStartingPosition(string arguments)
    {
        await using var fileSystem = new RgTestHost();
        fileSystem.Host.SetStandardInput(System.Text.Encoding.UTF8.GetBytes(new string('a', 32_000)));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", arguments, "(?s).*a[bc]", "-")));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        Assert.Equal(1, await tool.ExecuteAsync(fileSystem.Host, cancellation.Token));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-c")]
    [InlineData("-Uc")]
    public async Task Rg_ReleasesSequentialBlobBuffers(string options)
    {
        const int bufferSize = 512 * 1024;
        const int fileCount = 513;
        var store = new MemoryStore();
        var content = "x\n"u8.ToArray();
        var blob = store[(await store.WriteAsync(content, CancellationToken.None)).Hash];
        // Declared sizes reserve over 256MiB across files if buffers are not refunded.
        // Short content keeps matching cheap while exercising the same allocations.
        var files = Enumerable.Range(0, fileCount)
            .Select(index => TreeSource.BlobFile($"input{index}", bufferSize, blob)).ToArray();
        await using var fileSystem = new RgTestHost(TreeSource.Source(files));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", options, "^x", "/")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Equal(fileCount, fileSystem.GetOutput(FileDescriptor.StdOut).Count(character => character == '\n'));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-U")]
    [InlineData("-c")]
    public async Task Rg_OptionSearchesCancelPendingBlobReads(string option)
    {
        var store = new MemoryStore();
        var blob = new ObservedBlob(store[(await store.WriteAsync("hit\n"u8.ToArray(), CancellationToken.None)).Hash], delayOpen: true);
        await using var fileSystem = new RgTestHost(TreeSource.Source(TreeSource.BlobFile("input", 4, blob)));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", option, "hit", "/input")));
        using var cancellation = new CancellationTokenSource();

        var search = tool.ExecuteAsync(fileSystem.Host, cancellation.Token);
        Assert.Equal(1, blob.OpenCount);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => search.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, blob.CancelledOpenCount);
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-aUP", false, "^(a+)+$")]
    [InlineData("-aUP", true, "^(a+)+$")]
    [InlineData("-aP", false, "^(a+)+$")]
    [InlineData("-aP", true, "^(a+)+$")]
    [InlineData("-a", false, "^(a+)+$")]
    [InlineData("-a", true, "^(a+)+$")]
    [InlineData("-a", false, "^(a+){2,}$")]
    [InlineData("-aP", true, "(*NO_JIT)^(a+){2,}$")]
    public async Task Rg_BoundsBacktracking(string options, bool malformed, string pattern)
    {
        await using var fileSystem = new RgTestHost();
        var content = System.Text.Encoding.UTF8.GetBytes(new string('a', 4000) + "!");
        if (malformed)
            content = [.. content, 0xff];
        fileSystem.Host.SetStandardInput(content);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", options, pattern, "-")));

        Assert.Equal(2, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Contains("regex matching failed", fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdOut));
    }
    [Theory]
    [InlineData(OutputInputKind.Inline)]
    [InlineData(OutputInputKind.SmallBlob)]
    [InlineData(OutputInputKind.LargeBlob)]
    public async Task Rg_MultilineSpansBatchesAndPreservesInputBytes(OutputInputKind kind)
    {
        var text = string.Concat(Enumerable.Repeat("before\n", 255)) + "hité\0\nthere\nlast";
        await using var fileSystem = await OutputInputAsync(kind, text);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-aUn", "hité\\x00\\nthere", "/input")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Equal("/input:256:hité\0\n/input:257:there\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(OutputInputKind.Inline)]
    [InlineData(OutputInputKind.SmallBlob)]
    [InlineData(OutputInputKind.LargeBlob)]
    public async Task Rg_CountsEachFileWithoutLinePrefixesOrContext(OutputInputKind kind)
    {
        await using var fileSystem = await OutputInputAsync(kind, "hit hit\nmiss\nhit");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-cnC", "100", "hit", "/input")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Equal("/input:2\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-c", "^", "", "1024\n", 0)]
    [InlineData("-Uq", "^", "", "", 0)]
    [InlineData("-Uvq", "z", "", "", 0)]
    [InlineData("-Uvl", "z", "", "<stdin>\n", 0)]
    [InlineData("-Uvc -m 1", "z", "", "1\n", 0)]
    [InlineData("-Uc -m 1", "^", "", "1\n", 0)]
    [InlineData("-UPc -m 1", "(?s).+", "", "1\n", 0)]
    [InlineData("-Uc -m 1", "z", "z", "1\n", 0)]
    [InlineData("-Uvc", "z", "", "1024\n", 0)]
    [InlineData("-Uc", "z", "", "", 1)]
    [InlineData("-Un -m 1 -C 1", "^", "", "1:\n2-\n", 0)]
    [InlineData("-Uvn -m 1 -C 1", "z", "", "1:\n2-\n", 0)]
    [InlineData("-Uno -m 1", "z", "z", "1025:z\n", 0)]
    public async Task Rg_MultilineRetainsOnlyLinesNeededForOutput(
        string arguments, string pattern, string suffix, string expected, int exitCode)
    {
        await using var fileSystem = new RgTestHost();
        fileSystem.Host.SetStandardInput(System.Text.Encoding.UTF8.GetBytes(
            new string('\n', 1024) + suffix));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", [.. arguments.Split(' '), pattern, "-"])));

        Assert.Equal(exitCode, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Equal(expected, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-Uvc", "", "3145728\n")]
    [InlineData("-Un", "z", "3145729:z\n")]
    public async Task Rg_MultilineSummariesAndLateMatchesDoNotRetainAllLineMetadata(
        string arguments, string suffix, string expected)
    {
        // Metadata for every input line would exceed the production memory limit.
        var host = CreateRepeatedLineHost("\n"u8.ToArray(), 3 * 1024 * 1024,
            System.Text.Encoding.UTF8.GetBytes(suffix));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", arguments, "z", "-")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        var append = Assert.Single(host.Appends);
        Assert.Equal(FileDescriptor.StdOut, append.Descriptor);
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(expected), append.Content);
    }

    [Fact]
    public async Task Rg_MultilineBoundsWholeInput()
    {
        await using var fileSystem = new RgTestHost();
        const int AllowanceBytes = 1024 * 1024;
        var content = new byte[4 * 1024 * 1024];
        Array.Fill(content, (byte)'x');
        for (var index = 1023; index < content.Length; index += 1024)
            content[index] = (byte)'\n';
        fileSystem.Host.SetStandardInput(content);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-U", "x\\nx", "-")));

        using var budget = new Rg.SearchBudget(new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(AllowanceBytes));
        Assert.Equal(2, await tool.ExecuteAsync(fileSystem.Host, budget, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("memory budget", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_TextMultilineRetainsMalformedUtf8AroundMatches()
    {
        byte[] content = [(byte)'a', 0xff, (byte)'\n', (byte)'b', (byte)'\n'];
        await using var fileSystem = new RgTestHost(TreeSource.Source(TreeSource.File("input.ref", content)));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-aU", "a|b", "/input.ref")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Equal("/input.ref:a"u8.ToArray().Concat(new byte[] { 0xff })
            .Concat("\n/input.ref:b\n"u8.ToArray()), fileSystem.Host.StandardOutput.Content.ToArray());
    }
}
