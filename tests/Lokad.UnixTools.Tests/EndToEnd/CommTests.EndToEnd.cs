namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class CommTestsEndToEnd
{
    [Theory]
    [InlineData("-12", "c\n", "comm: file 1 is not in sorted order\ncomm: input is not in sorted order\n")]
    [InlineData("--check-order --nocheck-order -12", "c\n", "")]
    [InlineData("--nocheck-order --check-order --check-order --total", "\ta\n\tb\n\t\tc\n",
        "comm: file 1 is not in sorted order\n")]
    [InlineData("--total -12", "c\n2\t2\t1\ttotal\n",
        "comm: file 1 is not in sorted order\ncomm: input is not in sorted order\n")]
    public async Task OrderCheckingChangesThePointAtWhichOutputStops(string options, string output, string errors)
    {
        var tree = EndToEndHarness.BuildTree([("/left", "c\na\nb\n"), ("/right", "a\nb\nc\n")]);
        await using var result = await EndToEndHarness.RunScriptAsync($"comm {options} left right", tree);

        Assert.Equal(errors.Length == 0 ? 0 : 1, result.ExitCode);
        Assert.Equal(output, result.StdOut);
        Assert.Equal(errors, result.StdErr);
    }

    [Theory]
    [InlineData("-12", "c\na\nb\n", "")]
    [InlineData("-12 --check-order", "c\n", "comm: file 1 is not in sorted order\n")]
    public async Task AutomaticChecksAllowMatchingUnsortedStreams(string options, string output, string errors)
    {
        var tree = EndToEndHarness.BuildTree([("/left", "c\na\nb\n")]);
        await using var result = await EndToEndHarness.RunScriptAsync($"comm {options} left left", tree);

        Assert.Equal(errors.Length == 0 ? 0 : 1, result.ExitCode);
        Assert.Equal(output, result.StdOut);
        Assert.Equal(errors, result.StdErr);
    }

    [Theory]
    [InlineData("--total --total -13 --output-delimiter=:: --output-delimiter=::", "b\nc\n1::2::1::total\n")]
    [InlineData("--total -123 --output-delimiter=", "1\02\01\0total\n")]
    [InlineData("--output-delimiter=::", "::::a\n::b\n::c\nd\n")]
    public async Task TotalsIncludeSuppressedColumns(string options, string output)
    {
        var tree = EndToEndHarness.BuildTree([("/left", "a\nd"), ("/right", "a\nb\nc\n")]);
        await using var result = await EndToEndHarness.RunScriptAsync($"comm {options} left right", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(output, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task DelimitersMustAgreeBeforeOpeningFiles()
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "comm --output-delimiter=a --output-delimiter=b missing missing", EndToEndHarness.BuildTree([]));

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Equal("comm: multiple output delimiters specified\n", result.StdErr);
    }

    [Fact]
    public async Task NulModeRetainsLfAndTerminatesTheLastRecordAndTotal()
    {
        var tree = EndToEndHarness.BuildTree([("/a", "a\nb\0c"), ("/b", "a\nb\0d\0")]);
        await using var result = await EndToEndHarness.RunScriptAsync("comm -zz --zero-terminated --total a b", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("\t\ta\nb\0c\0\td\01\t1\t1\ttotal\0", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task SharedStdinYieldsInterleavedRecordsBeforeTheDiagnostic()
    {
        await using var result = await EndToEndHarness.RunScriptAsync("printf 'a\\nb\\nc\\nd\\n' | comm - -",
            EndToEndHarness.BuildTree([]));

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("a\n\tb\nc\n\td\n", result.StdOut);
        Assert.Equal("comm: -\n", result.StdErr);
    }
}
