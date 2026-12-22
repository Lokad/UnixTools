using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Tools.Rg;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    [Theory]
    [InlineData("-U", "a.b", 1, "")]
    [InlineData("--multiline-dotall", "a.b", 1, "")]
    [InlineData("-U --multiline-dotall", "a.b", 0, "a\nb\n")]
    [InlineData("--multiline-dotall --multiline-dotall -U", "a.b", 0, "a\nb\n")]
    [InlineData("-U --multiline-dotall --no-multiline-dotall", "a.b", 1, "")]
    [InlineData("--no-multiline-dotall --multiline-dotall -U", "a.b", 0, "a\nb\n")]
    [InlineData("-U --multiline-dotall --no-multiline-dotall --multiline-dotall", "a.b", 0, "a\nb\n")]
    [InlineData("-U --multiline-dotall --no-multiline", "a.b", 1, "")]
    [InlineData("-U --multiline-dotall --no-multiline -U", "a.b", 0, "a\nb\n")]
    [InlineData("-U --multiline-dotall --stop-on-nonmatch", "a.b", 1, "")]
    [InlineData("-UP --multiline-dotall", "a.b", 0, "a\nb\n")]
    [InlineData("-Ux --multiline-dotall", "a.b", 0, "a\nb\n")]
    [InlineData("-UF --multiline-dotall", "a.b", 1, "")]
    [InlineData("-U --multiline-dotall", "(?-s:a.b)", 1, "")]
    [InlineData("-U --no-multiline-dotall", "(?s:a.b)", 0, "a\nb\n")]
    [InlineData("-Uc --multiline-dotall", ".", 0, "4\n")]
    public Task DotallIsIndependentOfSearchModeAndInlineModifiers(string flags, string pattern, int status, string output) =>
        CheckRecordsAsync("a\nb\n", status, output, [.. flags.Split(' '), pattern]);

    [Theory]
    [InlineData("--trim --no-trim", "   a\n\ta\n a\n")]
    [InlineData("--no-trim --trim", "a\na\na\n")]
    [InlineData("--trim --column -b", "2:4:4:a\n3:2:9:a\n6:2:16:a\n")]
    [InlineData("--trim -n -B1", "1-z\n2:a\n3:a\n--\n5-c\n6:a\n")]
    [InlineData("--trim -M2", "a\na\na\n")]
    [InlineData("--trim -o", "a\na\na\n")]
    [InlineData("--passthru -n", "1-  z\n2:   a\n3:\ta\n4-b\n5-c\n6: a\n")]
    [InlineData("--passthrough -n -m1", "1-  z\n2:   a\n3-\ta\n4-b\n5-c\n6- a\n")]
    [InlineData("--passthru -n -o", "1-  z\n2:a\n3:a\n4-b\n5-c\n6:a\n")]
    [InlineData("--passthru -Un -o", "1-  z\n2:a\n3:a\n4-b\n5-c\n6:a\n")]
    [InlineData("-C1 --passthru -n", "1-  z\n2:   a\n3:\ta\n4-b\n5-c\n6: a\n")]
    [InlineData("-C1 --passthru -A0 -n", "2:   a\n3:\ta\n6: a\n")]
    [InlineData("--stop-on-nonmatch -n", "2:   a\n3:\ta\n")]
    [InlineData("--stop-on-nonmatch -nA2", "2:   a\n3:\ta\n4-b\n")]
    [InlineData("--stop-on-nonmatch --passthru -n", "1-  z\n2:   a\n3:\ta\n4-b\n")]
    [InlineData("--stop-on-nonmatch -v", "  z\n")]
    [InlineData("--stop-on-nonmatch -c", "2\n")]
    [InlineData("--stop-on-nonmatch -U -n", "2:   a\n3:\ta\n6: a\n")]
    public Task LineOptionsPreserveMatchSelectionAndSourcePositions(string flags, string expected) =>
        CheckRecordsAsync("  z\n   a\n\ta\nb\nc\n a\n", 0, expected, [.. flags.Split(' '), "a"]);

    [Theory]
    [InlineData("-U", "1:a\n3:a\n")]
    [InlineData("--stop-on-nonmatch --stop-on-nonmatch", "1:a\n")]
    [InlineData("-U --stop-on-nonmatch", "1:a\n")]
    [InlineData("--stop-on-nonmatch --multiline", "1:a\n3:a\n")]
    [InlineData("-U --stop-on-nonmatch -U", "1:a\n3:a\n")]
    [InlineData("--stop-on-nonmatch -U --stop-on-nonmatch", "1:a\n")]
    [InlineData("--stop-on-nonmatch -U --no-multiline", "1:a\n3:a\n")]
    [InlineData("--stop-on-nonmatch --no-multiline", "1:a\n")]
    [InlineData("-U --stop-on-nonmatch -c", "1\n")]
    public Task LastSearchModeWinsWithoutRestoringClearedStop(string flags, string expected) =>
        CheckRecordsAsync("a\nx\na\nx\n", 0, expected, ["-n", .. flags.Split(' '), "a"]);

    [Theory]
    [InlineData("-n", @"a\nb")]
    [InlineData("-Un --stop-on-nonmatch", @"a\nb")]
    [InlineData("--stop-on-nonmatch -U --no-multiline", @"a\nb")]
    [InlineData("-U --no-multiline", "a.b\naXb")]
    [InlineData("-F", "a\nb")]
    [InlineData("-c", @"a\x0ab")]
    [InlineData("--crlf", @"a\rb")]
    [InlineData("--null-data", @"a\x00b")]
    [InlineData("-n", @"[\n]")]
    public async Task RejectRecordTerminatorBeforeSearching(string flags, string pattern)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", [.. flags.Split(' '), pattern, "missing"])));
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("multiline", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.ResolutionBatches);
    }

    [Theory]
    [InlineData("-n --stop-on-nonmatch -U", @"a\nb", "a\nb\nc\na\nb\n", "1:a\n2:b\n4:a\n5:b\n")]
    [InlineData("-F", @"a\nb", "a\\nb\n", "a\\nb\n")]
    [InlineData("-n", @"a\\nb", "a\\nb\n", "1:a\\nb\n")]
    [InlineData("--null-data", @"a\nb", "a\nb\0c\0", "a\nb\0")]
    [InlineData("-n", @"[^\n]", "a\n", "1:a\n")]
    [InlineData("-n", @"[a\n]", "a\n", "1:a\n")]
    public Task AllowPatternsThatCanMatchInTheSelectedMode(string flags, string pattern, string input, string output) =>
        CheckRecordsAsync(input, 0, output, [.. flags.Split(' '), pattern]);

    [Theory]
    [InlineData("-v --stop-on-nonmatch", "a\nx\na\nx\n", "2:x\n4:x\n")]
    [InlineData("--stop-on-nonmatch -v", "a\nx\na\nx\n", "2:x\n4:x\n")]
    [InlineData("-v --stop-on-nonmatch", "x\na\nx\na\n", "1:x\n")]
    [InlineData("-v --stop-on-nonmatch", "xxx\na\nx\na\n", "1:xxx\n3:x\n")]
    [InlineData("-v --stop-on-nonmatch", "a\nx\na\nx\na\nx\n", "2:x\n4:x\n")]
    [InlineData("-v --stop-on-nonmatch", "a\nx\na\na\nx\n", "2:x\n")]
    [InlineData("-vc --stop-on-nonmatch", "a\nx\na\nx\n", "2\n")]
    [InlineData("-vc --stop-on-nonmatch", "x\na\nx\na\n", "1\n")]
    [InlineData("-vP --stop-on-nonmatch", "a\nx\na\nx\n", "2:x\n")]
    [InlineData("-vA1 --stop-on-nonmatch", "a\nx\na\nx\n", "2:x\n--\n4:x\n")]
    [InlineData("-vB1 --stop-on-nonmatch", "a\nx\na\nx\n", "1-a\n2:x\n3-a\n4:x\n")]
    public Task InvertedStopRespectsRunsAndTheEncodingProbe(string flags, string input, string output) =>
        CheckRecordsAsync(input, 0, output, ["-n", .. flags.Split(' '), "a"]);

    [Fact]
    public async Task NamedFileUsesOneWindowForShortInvertedSearch()
    {
        var host = new MockFileSystem();
        host.AddFile("/f", "x\na\nx\na\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-nv", "--stop-on-nonmatch", "a", "f")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("1:x\n3:x\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-n")]
    [InlineData("-Un")]
    public Task PassthruPrintsNonmatchesWithoutReportingSuccess(string flags) =>
        CheckRecordsAsync("x\ny", 1, "1-x\n2-y\n", "--passthru", flags, "z");

    [Fact]
    public Task TrimKeepsNonAsciiSpaceAndOriginalColumn() =>
        CheckRecordsAsync("\v\f a\n\u00a0a\n", 0, "1:4:a\n2:3:\u00a0a\n", "--trim", "--column", "a");

    [Theory]
    [InlineData("--field-match-separator=: --field-match-separator=/", "1/a\n2-b\n--\n4/a\n")]
    [InlineData("--context-separator=old --context-separator=", "1:a\n2-b\n\n4:a\n")]
    [InlineData("--context-separator=old --no-context-separator", "1:a\n2-b\n4:a\n")]
    [InlineData("--no-context-separator --context-separator=!", "1:a\n2-b\n!\n4:a\n")]
    [InlineData("--field-match-separator= --field-context-separator=::", "1a\n2::b\n--\n4a\n")]
    [InlineData("--field-match-separator=\\x00\\t\\q", "1\0\t\\qa\n2-b\n--\n4\0\t\\qa\n")]
    public Task FieldAndGroupSeparatorsAreIndependent(string flags, string expected) =>
        CheckRecordsAsync("a\nb\nc\na", 0, expected, ["-nA1", .. flags.Split(' '), "a"]);

    [Fact]
    public async Task HexEscapedSeparatorCanEmitInvalidUtf8()
    {
        var host = new MockFileSystem();
        host.SetStandardInput("a\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            "-n", "--field-match-separator=\\xff", "a", "-")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(new byte[] { 49, 255, 97, 10 }, host.GetOutputBytes(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("--heading -n", "d/a\n1:hit\n\nd/c\n1:hit\n")]
    [InlineData("--no-heading --heading -n0", "d/a\01:hit\n\nd/c\01:hit\n")]
    [InlineData("--heading -n --null-data", "d/a\01:hit\n\0\0d/c\01:hit\n\0")]
    [InlineData("--heading -n --crlf", "d/a\r\n1:hit\n\r\nd/c\r\n1:hit\n")]
    [InlineData("--heading -I", "hit\n\nhit\n")]
    [InlineData("--heading --no-heading -n", "d/a:1:hit\nd/c:1:hit\n")]
    [InlineData("--heading -n -C1 --context-separator=X", "d/a\n1:hit\n\nd/c\n1:hit\n")]
    [InlineData("--path-separator=X --path-separator=\\t -n", "d\ta:1:hit\nd\tc:1:hit\n")]
    [InlineData("--path-separator=X --path-separator= -n", "d/a:1:hit\nd/c:1:hit\n")]
    [InlineData("--path-separator=| --field-match-separator=:: --column -b", "d|a::1::1::0::hit\nd|c::1::1::0::hit\n")]
    [InlineData("--path-separator=X --field-match-separator=:: -c", "dXa:1\ndXc:1\n")]
    [InlineData("--path-separator=X -l", "dXa\ndXc\n")]
    public async Task HeadingAndPrintedPathsLeaveLookupsUnchanged(string flags, string output)
    {
        var host = new MockFileSystem();
        host.AddFile("/d/a", "hit\n");
        host.AddFile("/d/b", "miss\n");
        host.AddFile("/d/c", "hit\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            [.. flags.Split(' '), "--sort=path", "hit", "d/a", "d/b", "d/c"])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("--path-separator=é")]
    [InlineData("--path-separator=ab")]
    public async Task InvalidPathSeparatorsFailEvenWhenOverridden(string flag)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsType<Tools.Error>(SearchTestTools.ParseRg(BuildInvocation("rg",
            flag, "--path-separator=.", "a", "-")));
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("path-separator", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.ReadCallCount);
    }

    [Theory]
    [InlineData("--crlf -n -x", "1:a\r\n3:a\n4:a\r\r\n")]
    [InlineData("--crlf -n -Fx", "1:a\r\n3:a\n4:a\r\r\n")]
    [InlineData("--crlf -n -FxU", "1:a\r\n3:a\n4:a\r\r\n")]
    [InlineData("--crlf -n -xU", "1:a\r\n3:a\n4:a\r\r\n")]
    [InlineData("--crlf -nbo", "1:0:a\r\n3:6:a\r\n4:8:a\r\n")]
    [InlineData("--crlf -c", "3\r\n")]
    [InlineData("--crlf -l", "<stdin>\r\n")]
    [InlineData("--crlf --no-crlf -nx", "3:a\n")]
    [InlineData("--crlf --null-data -n", "1:a\r\nb\r\na\na\r\0")]
    [InlineData("--null-data --crlf -n", "1:a\r\n3:a\n4:a\r\r\n")]
    public Task CrlfKeepsOriginalLineEndingsAndOffsets(string flags, string expected) =>
        CheckRecordsAsync("a\r\nb\r\na\na\r", 0, expected, [.. flags.Split(' '), "a"]);

    [Theory]
    [InlineData("-n")]
    [InlineData("-Un")]
    public Task CrlfRegexAnchorsUseOriginalByteRanges(string flags) =>
        CheckRecordsAsync("a\r\nx\na\n", 0, "1:0:a\r\n3:5:a\r\n", flags, "-bo", "--crlf", "a$");

    private static async Task CheckRecordsAsync(string input, int status, string output, params string[] arguments)
    {
        var host = new MockFileSystem();
        host.SetStandardInput(input);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", [.. arguments, "-"])));
        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }
}
