using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Tools.Rg;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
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
    [InlineData("-n")]
    [InlineData("-Un")]
    public Task PassthruPrintsNonmatchesWithoutReportingSuccess(string flags) =>
        CheckRecordsAsync("x\ny", 1, "1-x\n2-y\n", "--passthru", flags, "z");

    [Fact]
    public Task TrimKeepsNonAsciiSpaceAndOriginalColumn() =>
        CheckRecordsAsync("\v\f a\n\u00a0a\n", 0, "1:4:a\n2:3:\u00a0a\n", "--trim", "--column", "a");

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
