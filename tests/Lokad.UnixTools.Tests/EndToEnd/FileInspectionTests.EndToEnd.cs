using Lokad.UnixTools.Tree;

namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class FileInspectionTestsEndToEnd
{
    [Fact]
    public async Task File_IdentifiesCommonContentAndReportsMissingPaths()
    {
        var tree = TreeSource.Source(
            TreeSource.File(
                "image.png",
                [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 73, 72, 68, 82],
                DateTimeOffset.UnixEpoch),
            TreeSource.File("table.csv", "a,b\n1,2\n"u8.ToArray(), DateTimeOffset.UnixEpoch),
            TreeSource.File("renamed.xlsx", [0x50, 0x4B, 0x03, 0x04], DateTimeOffset.UnixEpoch),
            TreeSource.File("binary.sample", [0x00, 0x01], DateTimeOffset.UnixEpoch),
            TreeSource.File("text.sample", "hello\n"u8.ToArray(), DateTimeOffset.UnixEpoch),
            TreeSource.File("utf8-bom", [0xEF, 0xBB, 0xBF, 0x68, 0x69], DateTimeOffset.UnixEpoch),
            TreeSource.Directory("folder", DateTimeOffset.UnixEpoch));

        await using var result = await EndToEndHarness.RunScriptAsync(
            "file /image.png /table.csv /renamed.xlsx /binary.sample /text.sample /utf8-bom /folder /missing",
            tree);

        Assert.Equal(
            "/image.png:     PNG image data\n"
            + "/table.csv:     CSV ASCII text\n"
            + "/renamed.xlsx:  Zip archive data, Microsoft Excel .xlsx extension\n"
            + "/binary.sample: data\n"
            + "/text.sample:   ASCII text\n"
            + "/utf8-bom:      Unicode text, UTF-8 text\n"
            + "/folder:        directory\n"
            + "/missing:       cannot open `/missing' (No such file or directory)\n",
            result.StdOut);
        Assert.Empty(result.StdErr);
        Assert.Equal(0, result.ExitCode);
    }

    [Theory]
    [InlineData("-f l --files-from=l", "a:    ASCII text\nlong: ASCII text\na:    ASCII text\nlong: ASCII text\n")]
    [InlineData("-f l -b a", "a:    ASCII text\nlong: ASCII text\nASCII text\n")]
    [InlineData("-bb -f l a long", "ASCII text\nASCII text\na:    ASCII text\nlong: ASCII text\n")]
    [InlineData("-f l -00 -fl", "a:    ASCII text\nlong: ASCII text\na\0ASCII text\0long\0ASCII text\0")]
    [InlineData("a -F= -f one -F/ long", "a= ASCII text\na/    ASCII text\nlong/ ASCII text\n")]
    [InlineData("-f empty", "")]
    [InlineData("-f -", "a:    ASCII text\nlong: ASCII text\n")]
    public async Task FileListsUseTheirOwnOptionsAndWidth(string args, string expected)
    {
        var tree = EndToEndHarness.BuildTree([("/a", "abc\n"), ("/long", "def\n"), ("/l", "a\nlong\n"),
            ("/one", "a"), ("/empty", "")]);
        await using var result = await EndToEndHarness.RunScriptAsync("file " + args, tree, "a\nlong\n"u8.ToArray());
        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal(expected, result.StdOut);
    }

    [Theory]
    [InlineData("-0 a", "a\0: ASCII text\n")]
    [InlineData("-00 a", "a\0ASCII text\0")]
    [InlineData("-0 --print0 -0 a", "a\0ASCII text\0")]
    [InlineData("-b0 a", "ASCII text\n")]
    [InlineData("-b00 a", "ASCII text\0")]
    [InlineData("-F= a", "a= ASCII text\n")]
    [InlineData("-F= -F/ a", "a/ ASCII text\n")]
    [InlineData("-F/ --separator== a", "a= ASCII text\n")]
    [InlineData("-0N -F/ a long", "a\0/ ASCII text\nlong\0/ ASCII text\n")]
    [InlineData("--no-pad a long", "a: ASCII text\nlong: ASCII text\n")]
    [InlineData("a 界 long", "a:    ASCII text\n界:   ASCII text\nlong: ASCII text\n")]
    [InlineData("-bb00 a long", "a\0ASCII text\0long\0ASCII text\0")]
    [InlineData("-00 missing", "missing\0cannot open `missing' (No such file or directory)\0")]
    public async Task PresentationOptionsSeparateLabelsPaddingAndRecordTerminators(string args, string expected)
    {
        var tree = EndToEndHarness.BuildTree([("/a", "abc\n"), ("/long", "def\n"), ("/界", "ghi\n")]);
        await using var result = await EndToEndHarness.RunScriptAsync("file " + args, tree);
        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal(expected, result.StdOut);
    }

    [Theory]
    [InlineData("file -", "/dev/stdin: ASCII text\n", 0)]
    [InlineData("file -b - ./- -", "ASCII text\nempty\nempty\n", 0)]
    [InlineData("file --brief -b ./-", "empty\n", 0)]
    [InlineData("file -bb ./- ./-", "./-: empty\n./-: empty\n", 0)]
    [InlineData("file -bbb ./- ./-", "empty\nempty\n", 0)]
    [InlineData("file -b missing ./-", "cannot open `missing' (No such file or directory)\nempty\n", 0)]
    [InlineData("file -bE missing ./-", "ERROR: cannot stat `missing' (No such file or directory)\nempty\n", 1)]
    public async Task BriefAndMissingModesRespectOperandOrder(string script, string expected, int status)
    {
        var tree = EndToEndHarness.BuildTree([("/-", "")]);
        await using var result = await EndToEndHarness.RunScriptAsync("printf 'text\\n' | " + script, tree);
        Assert.Equal(status, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal(expected, result.StdOut);
    }

    [Theory]
    [InlineData("file", "file")]
    public async Task InvalidOperands_ReturnCommandDiagnostics(string script, string command)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([]));

        Assert.NotEqual(0, result.ExitCode);
        Assert.StartsWith(command + ":", result.StdErr);
    }
}
