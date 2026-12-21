namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class SortTestsEndToEnd
{
    [Theory]
    [InlineData("sort -t '' /missing.txt", "sort: empty tab\n")]
    [InlineData("sort --field-separator= /missing.txt", "sort: empty tab\n")]
    [InlineData("sort -t '\\t' /missing.txt", "sort: multi-character tab ‘\\\\t’\n")]
    [InlineData("sort --field-separator='\\t' /missing.txt", "sort: multi-character tab ‘\\\\t’\n")]
    [InlineData("sep='\\t'; sort -t \"$sep\" /missing.txt", "sort: multi-character tab ‘\\\\t’\n")]
    public async Task Sort_RejectsInvalidExpandedSeparator(string script, string diagnostic)
    {
        var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([]));

        Assert.Equal(2, result.ExitCode);
        Assert.Equal(diagnostic, result.StdErr);
        Assert.Equal(string.Empty, result.StdOut);
    }

    [Fact]
    public async Task Sort_BackslashZeroSelectsNulFields()
    {
        var result = await EndToEndHarness.RunScriptAsync(
            "sort -t '\\0' -k2,2nr",
            EndToEndHarness.BuildTree([]),
            "a\02\nc\010\nb\01\n"u8.ToArray());

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("c\010\na\02\nb\01\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Sort_ReadsNumericRecordsFromShellLoop()
    {
        // Exceed the pipe's 64 queued chunks without running thousands of shell commands.
        var result = await EndToEndHarness.RunScriptAsync(
            "for i in {128..1}; do echo $i; done | sort -n",
            EndToEndHarness.BuildTree([]));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(string.Join('\n', Enumerable.Range(1, 128)) + "\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Theory]
    [InlineData("sort -u", "a\r\na\na\r\n", "a\na\r\n")]
    [InlineData("sort -zu", "a\r\0a\0a\r\0", "a\0a\r\0")]
    [InlineData("sort -t : -k2,2", "a:a\r\nz:a\n", "z:a\na:a\r\n")]
    public async Task Sort_PreservesCarriageReturnsInKeysAndUniqueRecords(string script, string input, string expected)
    {
        var result = await EndToEndHarness.RunScriptAsync(
            script, EndToEndHarness.BuildTree([]), System.Text.Encoding.UTF8.GetBytes(input));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Sort_ReportsMemoryLimitThroughRedirectedStderrInPipeline()
    {
        var tree = EndToEndHarness.BuildTree([("/input", new string('\n', 2 * 1024 * 1024))]);

        var result = await EndToEndHarness.RunScriptAsync(
            "sort /input 2>/error | head -n 1; cat /error", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("sort: shared memory budget exhausted\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Sort_DefaultLexicographic()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "b\nc\na\n")]);

        var result = await EndToEndHarness.RunScriptAsync("sort /file.txt", tree);

        Assert.Equal("a\nb\nc\n", result.StdOut);
    }

    [Fact]
    public async Task Sort_Numeric()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "10\n2\n1\n")]);

        var result = await EndToEndHarness.RunScriptAsync("sort -n /file.txt", tree);

        Assert.Equal("1\n2\n10\n", result.StdOut);
    }

    [Fact]
    public async Task Sort_Numeric_UsesLeadingNumber()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "10 b\n2 a\n1 c\n")]);

        var result = await EndToEndHarness.RunScriptAsync("sort -n /file.txt", tree);

        Assert.Equal("1 c\n2 a\n10 b\n", result.StdOut);
    }

    [Fact]
    public async Task Sort_Reverse()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "a\nb\n")]);

        var result = await EndToEndHarness.RunScriptAsync("sort -r /file.txt", tree);

        Assert.Equal("b\na\n", result.StdOut);
    }

    [Fact]
    public async Task Sort_Unique()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "a\na\nb\n")]);

        var result = await EndToEndHarness.RunScriptAsync("sort -u /file.txt", tree);

        Assert.Equal("a\nb\n", result.StdOut);
    }

    [Fact]
    public async Task Sort_ZeroTerminatedRecords()
    {
        var input = "two\0one\0three\0"u8.ToArray();

        var result = await EndToEndHarness.RunScriptAsync(
            "sort -z",
            EndToEndHarness.BuildTree([]),
            input);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("one\0three\0two\0", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Sort_ZeroTerminatedWorksInPipeline()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/b.txt", "b"),
            ("/a.txt", "a")
        ]);

        var result = await EndToEndHarness.RunScriptAsync("find / -type f -print0 | sort -z", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("/a.txt\0/b.txt\0", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Sort_PreservesCarriageReturnsInNewlineTerminatedRecords()
    {
        var result = await EndToEndHarness.RunScriptAsync(
            "sort",
            EndToEndHarness.BuildTree([]),
            "b\r\na\r\n"u8.ToArray());

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("a\r\nb\r\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Sort_KeySelection()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "b,2\na,1\nc,0\n")]);

        var result = await EndToEndHarness.RunScriptAsync("sort -t , -k 2,2 /file.txt", tree);

        Assert.Equal("c,0\na,1\nb,2\n", result.StdOut);
    }

    [Fact]
    public async Task Sort_KeySelection_NumericReverseSuffixes()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "b 2\na 10\nc 1\n")]);

        var result = await EndToEndHarness.RunScriptAsync("sort -k2nr /file.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("a 10\nb 2\nc 1\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Sort_KeySelection_RangeNumericReverseSuffixesWithAnsiTabSeparator()
    {
        var tree = EndToEndHarness.BuildTree([("/file.tsv", "b\t2\na\t10\nc\t1\n")]);

        var result = await EndToEndHarness.RunScriptAsync("sort -t $'\\t' -k2,2nr /file.tsv", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("a\t10\nb\t2\nc\t1\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Theory]
    [InlineData("-k2,2 -k3,3n")]
    [InlineData("-k 2,2 --key 3,3n")]
    [InlineData("--key=2,2 --key=3,3n")]
    public async Task Sort_RepeatedKeysWithAnsiTabSeparator(string keys)
    {
        var tree = EndToEndHarness.BuildTree([
            ("/input.tsv", "c\tA\t10\nd\tB\t1\nb\tA\t2\na\tA\t2\n")
        ]);

        var result = await EndToEndHarness.RunScriptAsync("sort -t $'\\t' " + keys + " /input.tsv", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("a\tA\t2\nb\tA\t2\nc\tA\t10\nd\tB\t1\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task Sort_RepeatedKeysFollowCommandLinePriority()
    {
        var result = await EndToEndHarness.RunScriptAsync(
            "sort -t: -k3,3n -k2,2",
            EndToEndHarness.BuildTree([]),
            "c:A:10\nd:B:1\nb:A:2\na:A:2\n"u8.ToArray());

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("d:B:1\na:A:2\nb:A:2\nc:A:10\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task Sort_ThreeKeysUseIndependentModifiers()
    {
        var result = await EndToEndHarness.RunScriptAsync(
            "sort -t: -k2f,2 -k3,3nr -k4,4V",
            EndToEndHarness.BuildTree([]),
            "z:Beta:2:v1\ny:alpha:2:v10\nx:Alpha:10:v2\nw:ALPHA:10:v1\nv:alpha:2:v2\n"u8.ToArray());

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("w:ALPHA:10:v1\nx:Alpha:10:v2\nv:alpha:2:v2\ny:alpha:2:v10\nz:Beta:2:v1\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-nr -k2,2f -k3,3", "x:alpha:10\ny:ALPHA:2\nz:beta:20\n")]
    [InlineData("-k2,2f -k3,3 -nr", "x:alpha:10\ny:ALPHA:2\nz:beta:20\n")]
    [InlineData("-n -k2f,2 -k3,3r", "y:ALPHA:2\nx:alpha:10\nz:beta:20\n")]
    public async Task Sort_OnlyUnmodifiedKeysInheritGlobalOptions(string options, string expected)
    {
        var result = await EndToEndHarness.RunScriptAsync(
            "sort -t: " + options,
            EndToEndHarness.BuildTree([]),
            "z:beta:20\ny:ALPHA:2\nx:alpha:10\n"u8.ToArray());

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-f", "B:x\na:x\n")]
    [InlineData("-fr", "a:x\nB:x\n")]
    public async Task Sort_EqualKeysUseWholeRecordAndGlobalReverse(string options, string expected)
    {
        var result = await EndToEndHarness.RunScriptAsync(
            "sort " + options + " -t: -k2,2",
            EndToEndHarness.BuildTree([]),
            "a:x\nB:x\n"u8.ToArray());

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-u", '\n', "a:A:2\nz:A:10\nx:B:1\n")]
    [InlineData("-ru", '\n', "x:B:1\na:A:2\nz:A:10\n")]
    [InlineData("-zu", '\0', "a:A:2\0z:A:10\0x:B:1\0")]
    public async Task Sort_UniqueUsesCompleteKeyTupleAndKeepsFirstInput(string options, char terminator, string expected)
    {
        var tree = EndToEndHarness.BuildTree([
            ("/first", $"z:A:10{terminator}a:A:2{terminator}x:B:1{terminator}"),
            ("/second", $"a:A:010{terminator}b:A:2{terminator}a:B:01")
        ]);

        var result = await EndToEndHarness.RunScriptAsync(
            "sort -t: " + options + " -k2,2 -k3,3n /first /second", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-nu", "10z\n10a\n2b\n02a\n", "2b\n10z\n")]
    [InlineData("-fu", "b\nB\na\nA\n", "a\nb\n")]
    [InlineData("-u -t: -k2,2", "z:A\nb:B\na:A\n", "z:A\nb:B\n")]
    [InlineData("-u -t: -k2,2 -k3,3", "z:A\nb:A:\na:A\n", "z:A\n")]
    [InlineData("-u -t: -k2 -k3,3", "z:A:x\na:A:y\nb:A:x\n", "z:A:x\na:A:y\n")]
    [InlineData("-u -t: -k2,2 -k3,3n", "z:A:1.9\na:A:1.1\nb:A:01.10\n", "a:A:1.1\nz:A:1.9\n")]
    [InlineData("-nu", "9223372036854775809.000000000000000001\n9223372036854775809\n9223372036854775808.999999999999999999\n",
        "9223372036854775808.999999999999999999\n9223372036854775809\n9223372036854775809.000000000000000001\n")]
    [InlineData("-nu", "x\n0\n-0.00\n+2\n.10\n0.1\n-.2\n-.10\n", "-.2\n-.10\nx\n.10\n")]
    [InlineData("-Vu", "v9223372036854775808\nv9223372036854775809\nv9223372036854775808\n",
        "v9223372036854775808\nv9223372036854775809\n")]
    [InlineData("-u -t: -k2,2 -k3,3V", "z:A:v100000000000000000000\na:A:v99999999999999999999\n",
        "a:A:v99999999999999999999\nz:A:v100000000000000000000\n")]
    [InlineData("-hu", "1024M\n1G\n", "1024M\n1G\n")]
    [InlineData("-hu", "-1024M\n-1G\n1024M\n1G\n", "-1G\n-1024M\n1024M\n1G\n")]
    [InlineData("-hu", "1.000000000000000001K\n1K\n01.00K\n", "1K\n1.000000000000000001K\n")]
    [InlineData("-hu", "0\n-0M\n0.00G\nx\n", "0\n")]
    [InlineData("-hu", "1Q\n1R\n1Y\n1Z\n1E\n1P\n1T\n1G\n1M\n1K\n1k\n1\n", "1\n1K\n1M\n1G\n1T\n1P\n1E\n1Z\n1Y\n1R\n1Q\n")]
    [InlineData("-u -k2,2 -k3,3", "a  b c\nz b c\n", "a  b c\nz b c\n")]
    [InlineData("-u -k2,2", "z a\rb\ny a\rc\n", "z a\rb\ny a\rc\n")]
    [InlineData("-zu -k2,2", "z a\nb\0y a\nc\0", "z a\nb\0")]
    [InlineData("-u -k2b,2 -k3,3", "a  b c\nz b c\n", "a  b c\n")]
    [InlineData("-u -b -k2,2 -k3,3", "a  b c\nz b c\n", "a  b c\n")]
    [InlineData("-u -k2,2b -k3,3", "a  b c\nz b c\n", "a  b c\nz b c\n")]
    [InlineData("-u -k2,2", "x \ny \t\nz\n", "z\nx \ny \t\n")]
    [InlineData("-ub -k1,1", " \n\t\n\n", " \n")]
    [InlineData("-u -t: -k2,2g -k3,3", "x:foo:a\ny:bar:a\nz:foo:b\n", "x:foo:a\nz:foo:b\n")]
    [InlineData("-u -t: -k2,2g -k3,3", "x:NaN:b\ny:nan:a\nz:nan:b\nw:NaN:a\n", "y:nan:a\nx:NaN:b\n")]
    [InlineData("-gu", "9007199254740992\n9007199254740993\n", "9007199254740992\n9007199254740993\n")]
    [InlineData("-gu", "1e400\n2e400\n10e399\n", "1e400\n2e400\n")]
    [InlineData("-gu", "2e-400\n1e-400\n10e-401\n", "1e-400\n2e-400\n")]
    [InlineData("-gu", "foo\nbar\nNaN\nnan\n-Infinity\n-inf\n-0\n+0\n1e400\nInf\nINFINITY\n",
        "foo\nNaN\n-Infinity\n-0\n1e400\nInf\n")]
    [InlineData("-gu", "nan\nNaN\n-nan\nnan(1)\nnan(2)\nnan(foo)\n", "nan\n-nan\nnan(1)\nnan(2)\n")]
    [InlineData("-gu", "0x1p0\n1\n0x.8p1\n0X2p0\n2.0\n", "0x1p0\n0X2p0\n")]
    [InlineData("-gu", "18446744073709551616\n18446744073709551617\n18446744073709551618\n",
        "18446744073709551616\n18446744073709551618\n")]
    [InlineData("-gu", "0x1p0\n0x1.0000000000000001p0\n0x1.0000000000000002p0\n",
        "0x1p0\n0x1.0000000000000002p0\n")]
    [InlineData("-gu", "0\n0x1p-16446\n0x1p-16445\n1e-5000\ninf\n1e5000\n",
        "0\n0x1p-16445\ninf\n")]
    public async Task Sort_UniqueUsesKeyComparisons(string options, string input, string expected)
    {
        var result = await EndToEndHarness.RunScriptAsync(
            "sort " + options, EndToEndHarness.BuildTree([]), System.Text.Encoding.UTF8.GetBytes(input));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-zub -k2,2", "z\nb\0x b\0", "z\nb\0")]
    [InlineData("-zu -k2b,2", "z\nb\0x b\0", "z\nb\0")]
    [InlineData("-zu -k2b,2 -k3,3n", "z\nb 2\0x b 02\0y b 1\0", "y b 1\0z\nb 2\0")]
    [InlineData("-z -k3g", "B\tK -1\0a\nb 0\0", "B\tK -1\0a\nb 0\0")]
    [InlineData("-zbu", "\nx\0 x\0\tx\0", "\nx\0")]
    [InlineData("-znu", "\n2\0x\01\0", "x\01\0\n2\0")]
    [InlineData("-zhu", "\n2K\0x\01K\0", "x\01K\0\n2K\0")]
    [InlineData("-zMu", "\nFeb\0Jan\0FEB\0", "Jan\0\nFeb\0")]
    [InlineData("-zdu", "a\nb\0ab\0", "a\nb\0ab\0")]
    public async Task Sort_ZeroTerminatedRecordsUseLfAsABlank(string options, string input, string expected)
    {
        var result = await EndToEndHarness.RunScriptAsync(
            "sort " + options, EndToEndHarness.BuildTree([]), System.Text.Encoding.UTF8.GetBytes(input));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task Sort_HelpPrintsUsage()
    {
        var tree = EndToEndHarness.BuildTree([]);

        var result = await EndToEndHarness.RunScriptAsync("sort --help", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Usage: sort", result.StdOut);
        Assert.Contains("--key=KEY", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Sort_KeySelection_ReverseSuffixDoesNotReverseTieBreak()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "b x\na x\n")]);

        var result = await EndToEndHarness.RunScriptAsync("sort -k2r /file.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("a x\nb x\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Sort_FoldCase()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "b\nA\n")]);

        var result = await EndToEndHarness.RunScriptAsync("sort -f /file.txt", tree);

        Assert.Equal("A\nb\n", result.StdOut);
    }

    [Fact]
    public async Task Sort_Version()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "v2\nv10\nv1\n")]);

        var result = await EndToEndHarness.RunScriptAsync("sort -V /file.txt", tree);

        Assert.Equal("v1\nv2\nv10\n", result.StdOut);
    }

    [Fact]
    public async Task Sort_HumanNumeric()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "2K\n1K\n")]);

        var result = await EndToEndHarness.RunScriptAsync("sort -h /file.txt", tree);

        Assert.Equal("1K\n2K\n", result.StdOut);
    }

    [Fact]
    public async Task Sort_GeneralNumeric_UsesLeadingNumber()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "10 a\n2 b\n")]);

        var result = await EndToEndHarness.RunScriptAsync("sort -g /file.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("2 b\n10 a\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }
}
