using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class SplitTestsEndToEnd
{
    [Theory]
    [InlineData("3", 3L)]
    [InlineData("+3", 3L)]
    [InlineData(" \t3", 3L)]
    [InlineData("K", 1024L)]
    [InlineData("2K", 2048L)]
    [InlineData("2kB", 2000L)]
    [InlineData("2KiB", 2048L)]
    [InlineData("2MB", 2_000_000L)]
    [InlineData("2MiB", 2_097_152L)]
    [InlineData("2m", 2_097_152L)]
    [InlineData("2mB", 2_000_000L)]
    [InlineData("2miB", 2_097_152L)]
    [InlineData("b", 512L)]
    [InlineData("7E", 8_070_450_532_247_928_832L)]
    [InlineData("9223372036854775807", long.MaxValue)]
    public async Task Split_ByteSizeUnitsSetTheActualChunkBoundary(string text, long expected)
    {
        var inputLength = expected <= 2 * 1024 * 1024 ? (int)expected + 1 : 7;
        await using var result = await EndToEndHarness.RunScriptAsync(
            ShellArgumentEscaping.JoinArguments(["split", "--bytes=" + text]),
            EndToEndHarness.BuildTree([]), new MemoryStore(), new byte[inputLength]);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        var first = await result.Host.FileTree.GetFileContentAsync("/xaa", CancellationToken.None);
        Assert.Equal(Math.Min(expected, inputLength), first.ContentSize);
        Assert.Equal(inputLength > expected, await EndToEndHarness.FileExistsAsync(result.Host, "/xab"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1 ")]
    [InlineData("1.5K")]
    [InlineData("1g")]
    [InlineData("1tiB")]
    [InlineData("1H")]
    [InlineData("1Kb")]
    [InlineData("1c")]
    [InlineData("c")]
    [InlineData(" K")]
    [InlineData("8E")]
    [InlineData("9223372036854775808")]
    public async Task Split_InvalidByteSizesFailBeforeReadingInput(string text)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            ShellArgumentEscaping.JoinArguments(["split", "--bytes=" + text, "/missing"]),
            EndToEndHarness.BuildTree([]));

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("invalid byte count", result.StdErr, StringComparison.Ordinal);
        Assert.False(await EndToEndHarness.FileExistsAsync(result.Host, "/xaa"));
    }

    [Theory]
    [InlineData("split -b 3 - /part")]
    [InlineData("split -b3 - /part")]
    [InlineData("split --bytes=3 - /part")]
    [InlineData("split --bytes 3 - /part")]
    [InlineData("split -b 3 /input /part")]
    public async Task Split_ByteChunksPreserveBinaryData(string script)
    {
        byte[] input = [0, 0xFF, (byte)'\r', (byte)'\n', 0x80, 0, 42];
        await using var result = await EndToEndHarness.RunScriptAsync(
            script,
            TreeSource.Source(TreeSource.File("input", input)),
            new MemoryStore(),
            input);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Empty(result.StdOut);
        Assert.Equal(input[..3], await EndToEndHarness.ReadFileBytesAsync(result.Host, "/partaa"));
        Assert.Equal(input[3..6], await EndToEndHarness.ReadFileBytesAsync(result.Host, "/partab"));
        Assert.Equal(input[6..], await EndToEndHarness.ReadFileBytesAsync(result.Host, "/partac"));
        Assert.False(await EndToEndHarness.FileExistsAsync(result.Host, "/partad"));
    }

    [Theory]
    [InlineData("-t, -l2 --separator=,", "a,,", "b\nc,tail")]
    [InlineData("--separator=, -l1", "a,", ",")]
    [InlineData("-b2 -t,", "a,", ",b")]
    public async Task Split_CustomSeparatorRetainsDelimitersAndPartialRecords(string options, string first, string second)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            $"split {options}", EndToEndHarness.BuildTree([]), new MemoryStore(), "a,,b\nc,tail"u8.ToArray());

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal(first, await EndToEndHarness.ReadFileAsync(result.Host, "/xaa"));
        Assert.Equal(second, await EndToEndHarness.ReadFileAsync(result.Host, "/xab"));
    }

    [Fact]
    public async Task Split_NulSeparatorsOnBufferBoundaryPreserveArbitraryRecordBytes()
    {
        var input = Enumerable.Repeat((byte)0xff, 65535).Concat(new byte[] { 0, 0, 0x80, 10 }).ToArray();
        await using var result = await EndToEndHarness.RunScriptAsync(
            "split -t '\\0' -l1", EndToEndHarness.BuildTree([]), new MemoryStore(), input);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(input[..65536], await EndToEndHarness.ReadFileBytesAsync(result.Host, "/xaa"));
        Assert.Equal(new byte[] { 0 }, await EndToEndHarness.ReadFileBytesAsync(result.Host, "/xab"));
        Assert.Equal(input[65537..], await EndToEndHarness.ReadFileBytesAsync(result.Host, "/xac"));
        Assert.False(await EndToEndHarness.FileExistsAsync(result.Host, "/xad"));
    }

    [Theory]
    [InlineData("-d", "00", "01")]
    [InlineData("-xx --hex-suffixes", "00", "01")]
    [InlineData("--numeric-suffixes=9 -dx", "09", "0a")]
    [InlineData("--hex-suffixes=9 -xd", "09", "10")]
    [InlineData("--hex-suffixes=0f", "0f", "10")]
    [InlineData("--hex-suffixes=00ee --hex-suffixes", "ee", "ef")]
    [InlineData("--numeric-suffixes", "00", "01")]
    [InlineData("--numeric-suffixes=", "00", "01")]
    [InlineData("--numeric-suffixes=7 --numeric-suffixes=", "00", "01")]
    [InlineData("--numeric-suffixes=0007 -d", "07", "08")]
    [InlineData("-d --numeric-suffixes=8 --numeric-suffixes=7", "07", "08")]
    [InlineData("-a1 -a3 --numeric-suffixes=7", "007", "008")]
    [InlineData("--suffix-length=3", "aaa", "aab")]
    [InlineData("-a3 -a0", "aa", "ab")]
    [InlineData("-da3", "000", "001")]
    public async Task Split_UsesRequestedOutputNames(string options, string first, string second)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            $"split -b2 {options} --additional-suffix=.txt - /part",
            EndToEndHarness.BuildTree([]), new MemoryStore(), "abcd"u8.ToArray());

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal("ab", await EndToEndHarness.ReadFileAsync(result.Host, $"/part{first}.txt"));
        Assert.Equal("cd", await EndToEndHarness.ReadFileAsync(result.Host, $"/part{second}.txt"));
    }

    [Theory]
    [InlineData("-x", 240, "/pef", "/pf000")]
    [InlineData("-d", 90, "/p89", "/p9000")]
    [InlineData("", 650, "/pyz", "/pzaaa")]
    public async Task Split_DefaultSuffixesGrowWithoutChangingSortOrder(
        string options, int transition, string previous, string next)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            $"split -b1 {options} - /p", EndToEndHarness.BuildTree([]),
            new MemoryStore(), new byte[transition + 1]);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal(new byte[1], await EndToEndHarness.ReadFileBytesAsync(result.Host, previous));
        Assert.Equal(new byte[1], await EndToEndHarness.ReadFileBytesAsync(result.Host, next));
        Assert.True(string.CompareOrdinal(previous, next) < 0);
    }

    [Theory]
    [InlineData("split -b2", "", false)]
    [InlineData("split -b2", "abcd", true)]
    public async Task Split_ByteModeDoesNotCreateAnEmptyTrailingFile(string script, string input, bool exists)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            script, EndToEndHarness.BuildTree([]), new MemoryStore(), Utf8Text.Encode(input));

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal(exists, await EndToEndHarness.FileExistsAsync(result.Host, "/xaa"));
        Assert.Equal(exists, await EndToEndHarness.FileExistsAsync(result.Host, "/xab"));
        Assert.False(await EndToEndHarness.FileExistsAsync(result.Host, "/xac"));
    }

    [Theory]
    [InlineData("split -t, -t:", "multiple separator")]
    [InlineData("split -t ''", "empty record")]
    [InlineData("split -té", "multi-character")]
    [InlineData("split -t --help", "multi-character")]
    [InlineData("split --hex-suffixes=ff -d", "numeric suffix")]
    [InlineData("split --hex-suffixes=Z --hex-suffixes=1", "hexadecimal suffix")]
    [InlineData("split --hex-suffixes=100", "too large")]
    [InlineData("split -b0", "invalid byte count")]
    [InlineData("split -b-1", "invalid byte count")]
    [InlineData("split -b8E", "invalid byte count")]
    [InlineData("split -b2 -l1", "cannot split")]
    [InlineData("split -l1 -l2", "cannot split")]
    [InlineData("split -a-1", "suffix length")]
    [InlineData("split -a256", "suffix length")]
    [InlineData("split --numeric-suffixes=100", "too large")]
    [InlineData("split --additional-suffix=/x", "directory separator")]
    [InlineData("split -b1 --additional-suffix=/x --additional-suffix=.txt", "directory separator")]
    [InlineData("split -b", "expects a value")]
    public async Task Split_InvalidOptionsDoNotCreateFiles(string script, string diagnostic)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            script, EndToEndHarness.BuildTree([]), new MemoryStore(), "content"u8.ToArray());

        Assert.Equal(1, result.ExitCode);
        Assert.Contains(diagnostic, result.StdErr, StringComparison.Ordinal);
        Assert.False(await EndToEndHarness.FileExistsAsync(result.Host, "/xaa"));
    }

    [Theory]
    [InlineData("--help /missing /absent/prefix extra")]
    [InlineData("/missing /absent/prefix extra --help")]
    [InlineData("--help --help")]
    [InlineData("--help --unknown")]
    [InlineData("--help -b0")]
    [InlineData("--help -b")]
    [InlineData("--numeric-suffixes=100 --help")]
    public async Task Split_HelpAvoidsInputAndOutputAccess(string arguments)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "split " + arguments, EndToEndHarness.BuildTree([]));

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.StartsWith("Usage: split", result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain('\r', result.StdOut);
        Assert.Contains("--bytes", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("676", result.StdOut, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("-b0")]
    [InlineData("-l0")]
    [InlineData("-a-1")]
    [InlineData("--numeric-suffixes=x")]
    [InlineData("--additional-suffix=/x")]
    [InlineData("--unknown")]
    public async Task Split_InvalidOptionsBeforeHelpStillFail(string arguments)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "split " + arguments + " --help", EndToEndHarness.BuildTree([]));

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.StartsWith("split:", result.StdErr, StringComparison.Ordinal);
        Assert.False(await EndToEndHarness.FileExistsAsync(result.Host, "/xaa"));
    }

    [Fact]
    public async Task Split_TerminatorAndOptionLookingSuffixRemainData()
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "split -b1 --additional-suffix --help -- - --help",
            EndToEndHarness.BuildTree([]), new MemoryStore(), "x"u8.ToArray());

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Empty(result.StdErr);
        Assert.Equal("x", await EndToEndHarness.ReadFileAsync(result.Host, "/--helpaa--help"));
    }

    [Theory]
    [InlineData("-b b")]
    [InlineData("-bb")]
    [InlineData("--bytes=b")]
    public async Task Split_UnitOnlyByteCountIsOneValue(string options)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            $"split {options}", EndToEndHarness.BuildTree([]), new MemoryStore(), "content"u8.ToArray());

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal("content", await EndToEndHarness.ReadFileAsync(result.Host, "/xaa"));
        Assert.False(await EndToEndHarness.FileExistsAsync(result.Host, "/xab"));
    }

    [Fact]
    public async Task Split_AutomaticSuffixGrowthRetainsTheOutputFileCap()
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "split -b1 - /p", EndToEndHarness.BuildTree([]), new MemoryStore(), new byte[677]);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("split: output file limit of 676 exceeded\n", result.StdErr);
        Assert.Equal(new byte[1], await EndToEndHarness.ReadFileBytesAsync(result.Host, "/pzaaz"));
        Assert.False(await EndToEndHarness.FileExistsAsync(result.Host, "/pzaba"));
    }

    [Theory]
    [InlineData("split -l 2 /input /parts/")]
    [InlineData("cat /input | split -l 2 - /parts/")]
    public async Task Split_CreatesAlphabeticChunksAndPreservesFinalLine(string command)
    {
        var tree = EndToEndHarness.BuildTree(
            ["/parts"],
            [("/input", "a\nb\nc")]);

        await using var result = await EndToEndHarness.RunScriptAsync(
            command + "; cat /parts/aa /parts/ab",
            tree,
            new MemoryStore());

        Assert.Equal("a\nb\nc", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("a\nb\n", await EndToEndHarness.ReadFileAsync(result.Host, "/parts/aa"));
        Assert.Equal("c", await EndToEndHarness.ReadFileAsync(result.Host, "/parts/ab"));
    }

    [Fact]
    public async Task Split_StreamsLargeNewlineFreeInput()
    {
        var input = new byte[400_000];
        Array.Fill(input, (byte)'x');

        await using var result = await EndToEndHarness.RunScriptAsync(
            "split -l 1 - /part",
            EndToEndHarness.BuildTree([]),
            new MemoryStore(),
            input);

        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(input, await EndToEndHarness.ReadFileBytesAsync(result.Host, "/partaa"));
    }

    [Theory]
    [InlineData("split -l 0", "split")]
    public async Task InvalidOperands_ReturnCommandDiagnostics(string script, string command)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([]));

        Assert.NotEqual(0, result.ExitCode);
        Assert.StartsWith(command + ":", result.StdErr);
    }

    [Fact]
    public async Task Split_PreservesCrAndBinaryBytesAtLineBoundaries()
    {
        var input = new byte[] { 0, 0xFF, (byte)'\r', (byte)'\n', 0x80, (byte)'\r' };
        await using var result = await EndToEndHarness.RunScriptAsync(
            "split -l 1 - /part",
            EndToEndHarness.BuildTree([]),
            new MemoryStore(),
            input);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Empty(result.StdErr);
        Assert.Equal(input[..4], await EndToEndHarness.ReadFileBytesAsync(result.Host, "/partaa"));
        Assert.Equal(input[4..], await EndToEndHarness.ReadFileBytesAsync(result.Host, "/partab"));
        Assert.False(await EndToEndHarness.FileExistsAsync(result.Host, "/partac"));
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("x\n", true)]
    public async Task Split_DoesNotCreateAnEmptyTrailingChunk(string input, bool firstExists)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "split -l 1",
            EndToEndHarness.BuildTree([]),
            new MemoryStore(),
            Utf8Text.Encode(input));

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Empty(result.StdErr);
        Assert.Equal(firstExists, await EndToEndHarness.FileExistsAsync(result.Host, "/xaa"));
        Assert.False(await EndToEndHarness.FileExistsAsync(result.Host, "/xab"));
    }

    [Fact]
    public async Task Split_DefaultsToOneThousandLinesPerChunk()
    {
        var first = string.Concat(Enumerable.Repeat("x\n", 1000));
        await using var result = await EndToEndHarness.RunScriptAsync(
            "split",
            EndToEndHarness.BuildTree([]),
            new MemoryStore(),
            Utf8Text.Encode(first + "tail"));

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Empty(result.StdErr);
        Assert.Equal(first, await EndToEndHarness.ReadFileAsync(result.Host, "/xaa"));
        Assert.Equal("tail", await EndToEndHarness.ReadFileAsync(result.Host, "/xab"));
        Assert.False(await EndToEndHarness.FileExistsAsync(result.Host, "/xac"));
    }
}
