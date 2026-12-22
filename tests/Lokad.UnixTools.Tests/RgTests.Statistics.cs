using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tools.Rg;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    [Theory]
    [InlineData("aa\na\n", 3, 2, 5, 7)]
    [InlineData("aa\na\n", 3, 2, 5, 7, "--stats")]
    [InlineData("aa\na\n", 3, 2, 5, 7, "--no-stats", "--stats")]
    [InlineData("a\na\na\n", 3, 2, 6, 7, "-o")]
    [InlineData("x\nx\nx\n", 3, 2, 6, 7, "-o", "-r", "x")]
    [InlineData("aa\n", 2, 1, 3, 3, "-m1")]
    [InlineData("b\n", 0, 1, 2, 7, "-v")]
    [InlineData("2\n", 3, 2, 0, 7, "-c")]
    [InlineData("3\n", 3, 2, 0, 7, "--count-matches")]
    [InlineData("<stdin>\n", 3, 2, 0, 7, "-l")]
    [InlineData("aa\na\n", 3, 2, 5, 7, "-U")]
    public async Task StatisticsAccountForSelectedLinesAndPrintedBytes(
        string prefix, int matches, int lines, int printed, int searched, params string[] options)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("aa\na\nb\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", ["--stats", .. options, "a", "-"])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        var counters = $"{prefix}\n{matches} matches\n{lines} matched lines\n1 files contained matches\n" +
            $"1 files searched\n{printed} bytes printed\n{searched} bytes searched\n";
        var text = host.GetOutput(FileDescriptor.StdOut);
        Assert.StartsWith(counters, text);
        Assert.Matches(@"^\d+\.\d{6} seconds spent searching\n\d+\.\d{6} seconds total\n\z", text[counters.Length..]);
    }

    [Theory]
    [InlineData("a", 0, 3, 2, 1)]
    [InlineData("z", 1, 0, 0, 0)]
    public async Task QuietStatisticsSearchAllFiles(string pattern, int status, int matches, int lines, int files)
    {
        var host = new MockFileSystem();
        host.AddFile("/first", "aa\na\nb\n");
        host.AddFile("/second", "b\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-qF", "--stats", pattern, "first", "second")));
        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.StartsWith($"\n{matches} matches\n{lines} matched lines\n{files} files contained matches\n" +
            "2 files searched\n0 bytes printed\n9 bytes searched\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task StatisticsReportWriteFailureAfterSearch()
    {
        var host = new MockFileSystem();
        host.AddFile("/first", "aa\n");
        host.AppendError = new OperationError("write failed\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-qF", "--stats", "a", "first")));
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(0, host.OpenFileCount);
    }
}
