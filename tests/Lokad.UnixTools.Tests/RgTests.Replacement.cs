using System.Text.Json;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools.Rg;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    [Theory]
    [InlineData("-rX -rY", " Y\nYY\nYb\n")]
    [InlineData("-rY -rX", " X\nXX\nXb\n")]
    [InlineData("--replace=Y --replace=X", " X\nXX\nXb\n")]
    [InlineData("-r=X", " X\nXX\nXb\n")]
    [InlineData("-r==X", " =X\n=X=X\n=Xb\n")]
    [InlineData("-r[$0]", " [a]\n[a][a]\n[a]b\n")]
    [InlineData("-r$$${0}$00", " $aa\n$aa$aa\n$aab\n")]
    [InlineData("-rX -v -C1 -n", "3-Xb\n4:c\n")]
    [InlineData("-rX --passthru --column", "1:2: X\n2:1:XX\n3:1:Xb\n4-c\n")]
    [InlineData("-rXY --column -ob", "1:2:1:XY\n2:1:3:XY\n2:3:5:XY\n3:1:6:XY\n")]
    [InlineData("-rXY -U --column -ob", "1:2:1:XY\n2:1:3:XY\n2:3:5:XY\n3:1:6:XY\n")]
    [InlineData("-rXY -U --column -b", "1:2:0: XY\n2:1:3:XYXY\n3:1:6:XYb\n")]
    [InlineData("-rXY -Fc", "3\n")]
    public Task ReplacementOptionsTransformOutputAfterSelection(string flags, string output) =>
        CheckRecordsAsync(" a\naa\nab\nc\n", 0, output, [.. flags.Split(' '), "a"]);

    [Theory]
    [InlineData("-rX", "a\\na", "1: XXb\n")]
    [InlineData("-rX", "a\\n", "1: XaX\n")]
    [InlineData("-r[$0]", "a\\na", "1: [a\n2:a][a\n3:a]b\n")]
    [InlineData("-or[$0]", "a\\na", "1:[a\n2:a]\n2:[a\n3:a]\n")]
    public Task ReplacementCanConsumeAndReinsertRecordBoundaries(string flag, string pattern, string output) =>
        CheckRecordsAsync(" a\naa\nab\nc\n", 0, output, "-Un", flag, pattern);

    [Fact]
    public Task ReplacementCanBeEmpty() =>
        CheckRecordsAsync("aa\nab\n", 0, "1:\n2:b\n", "-Fn", "-r", "", "a");

    [Theory]
    [InlineData("$1")]
    [InlineData("${name}")]
    public async Task ReplacementRejectsUnavailableCapturesBeforeReading(string value)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsType<Tools.Error>(SearchTestTools.ParseRg(BuildInvocation("rg", "-r", value, "(a)", "-")));
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("whole match", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.ReadCallCount);
    }

    [Fact]
    public async Task ReplacementPreservesSurroundingBytesAndReleasesMemory()
    {
        var memory = new MemoryGovernor(1024 * 1024);
        var host = new MockFileSystem { MemoryBudget = memory };
        host.AddFile("/bytes", new byte[] { 255, 97, 254 });
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-aF", "-r", "$0$0", "a", "bytes")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(new byte[] { 255, 97, 97, 254, 10 }, host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal(0, memory.ReservedBytes);
    }

    [Fact]
    public async Task ReplacementJsonPreservesSourceAndAddsEachExpansion()
    {
        var host = new MockFileSystem();
        host.SetStandardInput("aA\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-Fi", "--json", "-r[$0]", "a", "-")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        var match = JsonSerializer.Deserialize<JsonElement>(host.GetOutput(FileDescriptor.StdOut).Split('\n')[1])
            .GetProperty("data");
        Assert.Equal("aA\n", match.GetProperty("lines").GetProperty("text").GetString());
        var spans = match.GetProperty("submatches");
        Assert.Equal("[a]", spans[0].GetProperty("replacement").GetProperty("text").GetString());
        Assert.Equal("[A]", spans[1].GetProperty("replacement").GetProperty("text").GetString());
        Assert.Equal(1, spans[1].GetProperty("start").GetInt32());
    }
}
