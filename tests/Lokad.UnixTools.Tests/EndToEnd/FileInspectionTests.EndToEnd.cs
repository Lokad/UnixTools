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
                [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00],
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
            "/image.png: PNG image data\n"
            + "/table.csv: CSV text\n"
            + "/renamed.xlsx: Zip archive data, Microsoft Excel .xlsx extension\n"
            + "/binary.sample: data\n"
            + "/text.sample: ASCII text\n"
            + "/utf8-bom: Unicode text, UTF-8 text\n"
            + "/folder: directory\n"
            + "/missing: cannot open `/missing' (No such file or directory)\n",
            result.StdOut);
        Assert.Empty(result.StdErr);
        Assert.Equal(0, result.ExitCode);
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
