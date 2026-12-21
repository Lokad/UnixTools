namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class DiffModesTests
{
    [Theory]
    [InlineData("", 1, "Binary files /a and /b differ\n")]
    [InlineData("-ii -Lold -Lnew", 1, "Binary files old and new differ\n")]
    [InlineData("-qi", 1, "Files /a and /b differ\n")]
    [InlineData("-aa", 1, "1c1\n< a\0\n---\n> A\0\n")]
    [InlineData("--text -is", 0, "Files /a and /b are identical\n")]
    [InlineData("-aiq -ss -Lbefore -Lafter", 0, "Files before and after are identical\n")]
    public async Task BinaryClassificationPrecedesComparisonOptions(string options, int code, string output)
    {
        var tree = EndToEndHarness.BuildTree([("/a", "a\0\n"), ("/b", "A\0\n")]);
        await using var result = await EndToEndHarness.RunScriptAsync($"diff {options} /a /b", tree);

        Assert.Equal(code, result.ExitCode);
        Assert.Equal(output, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData(4095, "Binary files /a and - differ\n")]
    [InlineData(4096, "1c1\n< a\n---\n> b\n")]
    public async Task BinaryDetectionSamplesInitialBlockOnEitherInput(int offset, string output)
    {
        var suffix = new string('x', offset - 2) + "\0\n";
        var tree = EndToEndHarness.BuildTree([("/a", "a\n" + suffix)]);
        await using var result = await EndToEndHarness.RunScriptAsync("diff /a -", tree, System.Text.Encoding.UTF8.GetBytes("b\n" + suffix));

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(output, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-B", "a\n\nb\n", "a\nb\n", 0, "")]
    [InlineData("-qBs", "a\n\nb\n", "a\nb\n", 0, "Files /a and /b are identical\n")]
    [InlineData("-iwBB", "ÉtÉ\n \t\nb\n", "été\nB\n", 0, "")]
    [InlineData("-B", "a\n \nb\n", "a\nb\n", 1, "2d1\n<  \n")]
    [InlineData("-B", "a\n\nx\n", "a\ny\n", 1, "2,3c2\n< \n< x\n---\n> y\n")]
    [InlineData("-qB", "a\n\nx\n", "a\ny\n", 1, "Files /a and /b differ\n")]
    [InlineData("-B", "a\n\nb\nc\nd\ne\n", "a\nb\nc\nd\nf\n", 1, "6c5\n< e\n---\n> f\n")]
    [InlineData("-B -U1", "a\n\nb\nc\nd\ne\n", "a\nb\nc\nd\nf\n", 1, "--- /a\n+++ /b\n@@ -5,2 +4,2 @@\n d\n-e\n+f\n")]
    [InlineData("-B -U2", "a\n\nb\nc\nd\ne\n", "a\nb\nc\nd\nf\n", 1, "--- /a\n+++ /b\n@@ -1,6 +1,5 @@\n a\n-\n b\n c\n d\n-e\n+f\n")]
    [InlineData("--ignore-case", "x\nÉté\nz\n", "y\nété\nw\n", 1, "1c1\n< x\n---\n> y\n3c3\n< z\n---\n> w\n")]
    public async Task ComparisonKeepsOriginalLineNumbersAndOnlySkipsEntireBlankChanges(
        string options, string left, string right, int code, string output)
    {
        var tree = EndToEndHarness.BuildTree([("/a", left), ("/b", right)]);
        await using var result = await EndToEndHarness.RunScriptAsync($"diff {options} /a /b", tree);

        Assert.Equal(code, result.ExitCode);
        Assert.Equal(output, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task ReportIdenticalWorksWithSharedStdin()
    {
        await using var result = await EndToEndHarness.RunScriptAsync("diff --report-identical-files - -", EndToEndHarness.BuildTree([]));
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("Files - and - are identical\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }
}
