using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tools.Rg;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    [Theory]
    [InlineData("--max-bytes=2 --max-bytes 5", "aa\na\n")]
    [InlineData("--max-bytes=5 --max-bytes +2", "aa\n")]
    [InlineData("--max-bytes 1", "a\n")]
    [InlineData("--max-bytes 0", "")]
    [InlineData("--max-bytes 18446744073709551615", "aa\na\na\n")]
    [InlineData("--max-bytes=4 -c", "2\n")]
    [InlineData("--max-bytes=4 -U", "aa\na\n")]
    [InlineData("--max-bytes=4 --null-data", "aa\na\0")]
    public async Task Rg_SearchesTheFinalByteLimitOfEachFile(string options, string output)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "aa\na\na\n");
        host.AddFile("/b", "aa\na\na\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            [.. options.Split(' '), "-I", "a", "/a", "/b"])));

        Assert.Equal(output.Length == 0 ? 1 : 0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output + output, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-0")]
    [InlineData("1K")]
    [InlineData("18446744073709551616")]
    public async Task Rg_InvalidByteLimitFailsBeforeAValidOverride(string value)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsAssignableFrom<IShellTool>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "--max-bytes", value, "--max-bytes=1", "a", "-")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("--max-bytes", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.ReadCallCount);
    }

    [Theory]
    [InlineData("0", "", "ab\0c")]
    [InlineData("1", "a\n", "b\0c")]
    [InlineData("2", "ab\n", "\0c")]
    public async Task Rg_LeavesTheStdinSuffixUnconsumedAndOutsideTheBinaryProbe(string limit, string output, string suffix)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("ab\0c");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--max-bytes", limit, "a")));

        Assert.Equal(output.Length == 0 ? 1 : 0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        using var rest = await host.ReadAsync(FileDescriptor.StdIn, DescriptorReadRequest.UpTo(10), CancellationToken.None);
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(suffix), rest.Content.ToArray());
    }

    [Theory]
    [InlineData("2", "")]
    [InlineData("3", "�\n")]
    [InlineData("4", "é\n")]
    [InlineData("5", "é�\n")]
    public async Task Rg_AppliesByteLimitAfterInflationBeforeBomAndDecoding(string limit, string output)
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = 1 };
        host.AddFile("/input.gz", GzipBytes(EncodeSearchInput("utf-16le", true, "éa\n")));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-azF", "--max-bytes", limit, "", "/input.gz")));

        Assert.Equal(output.Length == 0 ? 1 : 0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-Eauto", "C30A")]
    [InlineData("-Eutf-8", "EFBFBD0A")]
    public async Task Rg_PreservesTruncatedUtf8UnlessDecodingExplicitly(string codec, string hex)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("éa\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-aF", codec, "--max-bytes=1", "", "-")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(Convert.FromHexString(hex), host.GetOutputBytes(FileDescriptor.StdOut));
    }
}
