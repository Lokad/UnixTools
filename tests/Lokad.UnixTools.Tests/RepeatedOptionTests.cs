using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class RepeatedOptionTests
{
    [Theory]
    [InlineData("-o out -o out", 0)]
    [InlineData("-oout --output=out", 0)]
    [InlineData("-o out -o other", 2)]
    [InlineData("-o other -o out", 2)]
    [InlineData("-t, -t: -o out", 2)]
    [InlineData("-t: -t, -o out", 2)]
    [InlineData("-nn -o out", 0)]
    [InlineData("--sort=invalid --sort=numeric -o out", 1)]
    [InlineData("-cC -o out", 2)]
    [InlineData("-Cc -o out", 2)]
    public async Task SortChecksOutputAndModeConflictsBeforeWriting(string flags, int status)
    {
        var host = new MockFileSystem();
        host.AddFile("/input", "2\n1\n");
        host.AddFile("/out", "original");
        if (status != 0)
            host.BeforeWritableOpen = _ => Assert.Fail("Unexpected writable open");
        await CheckAsync(host, "sort", [.. flags.Split(' '), "input"], status, "");
        Assert.Equal(status == 0 ? "1\n2\n" : "original", host.ReadFile("/out"));
        Assert.False(host.FileExists("/other"));
        Assert.Equal("2\n1\n", host.ReadFile("/input"));
    }

    [Theory]
    [InlineData("-j1 -j1", 0, "k left right\n")]
    [InlineData("-1 1 -1 1 -2 1 -2 1", 0, "k left right\n")]
    [InlineData("-j1 -j2", 1, "")]
    [InlineData("-j2 -j1", 1, "")]
    [InlineData("-jbad -j1", 1, "")]
    [InlineData("-t, -t:", 1, "")]
    [InlineData("-e X -e Y", 1, "")]
    [InlineData("-o auto -o auto", 0, "k left right\n")]
    [InlineData("-o 2.2 -o 1.2", 0, "right left\n")]
    [InlineData("-o 1.2 -o 2.2", 0, "left right\n")]
    public Task JoinChecksFieldsButAccumulatesOutputFormats(string flags, int status, string output) =>
        CheckAsync(Inputs(), "join", [.. flags.Split(' '), "a", "b"], status, output);

    [Theory]
    [InlineData("-d, -d,", 0, "k left,k right\n")]
    [InlineData("-d, -d:", 0, "k left:k right\n")]
    [InlineData("-d: -d,", 0, "k left,k right\n")]
    [InlineData("-d \\ -d:", 0, "k left:k right\n")]
    [InlineData("-d: -d \\", 1, "")]
    [InlineData("-ss", 0, "k left\nk right\n")]
    public Task PasteDecodesOnlyTheFinalDelimiterList(string flags, int status, string output) =>
        CheckAsync(Inputs(), "paste", [.. flags.Split(' '), "a", "b"], status, output);

    [Theory]
    [InlineData("-O1 -O2", 0, "b  a  c\n")]
    [InlineData("-O2 -O1", 0, "a  b  c\n")]
    [InlineData("-H2 -H2", 0, "a  c\n")]
    [InlineData("-H2 -H1", 0, "b  c\n")]
    [InlineData("-H0 -H2", 0, "a  c\n")]
    [InlineData("-l0 -l2", 1, "")]
    [InlineData("-lbad -l2", 1, "")]
    public Task ColumnUsesLastSelectorAndValidatesEachLimit(string flags, int status, string output)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("a:b:c\n");
        return CheckAsync(host, "column", ["-t", "-s:", .. flags.Split(' ')], status, output);
    }

    private static MockFileSystem Inputs()
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "k left\n");
        host.AddFile("/b", "k right\n");
        return host;
    }

    private static async Task CheckAsync(MockFileSystem host, string command, string[] arguments, int status, string output)
    {
        var tool = UnixToolRegistry.All.Factories[command](BuildInvocation(command, arguments));
        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
        var error = host.GetOutput(FileDescriptor.StdErr);
        if (status == 0)
            Assert.Empty(error);
        else
            Assert.StartsWith(command + ":", error);
        Assert.Equal(0, host.OpenFileCount);
    }
}
