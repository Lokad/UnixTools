using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class SedRecordTests
{
    [Theory]
    [InlineData("1,/a/p", "a\nb\na\n")]
    [InlineData("0,/a/p", "a\n")]
    [InlineData("/a/,/a/p", "a\nb\na\n")]
    [InlineData("2~2p", "b\nc\ne\n")]
    [InlineData("0~2=", "2\n4\n6\n")]
    [InlineData("1~2,/a/p", "a\nb\na\nd\ne\n")]
    [InlineData("2~0p", "b\n")]
    [InlineData("2,~2=", "2\n3\n4\n")]
    [InlineData("1,+2p", "a\nb\na\n")]
    [InlineData("/a/,+1p", "a\nb\na\nc\n")]
    [InlineData("4,+0p", "c\n")]
    [InlineData("4,2p", "c\n")]
    [InlineData("5,+9223372036854775807=", "5\n6\n")]
    [InlineData("4294967297=", "")]
    [InlineData("N;=", "2\n4\n6\n")]
    public Task RangeAndRecordNumber(string script, string expected) =>
        CheckAsync("a\nb\na\nc\nd\ne\n", expected, "-n", script);

    [Theory]
    [InlineData("s/a*/X/g", "a\nabb\naaa\naababc\n\n", "X\nXbXbX\nX\nXbXbXcX\nX\n")]
    [InlineData("s/a*/X/2g", "a\nabb\naaa\naababc\n\n", "a\nabXbX\naaa\naabXbXcX\n\n")]
    [InlineData("s/a*/X/2", "a\nabb\naaa\naababc\n\n", "a\nabXb\naaa\naabXbc\n\n")]
    [InlineData("s/a/X/g2", "a\naaa\naa", "a\naXX\naX")]
    [InlineData(@"s/\(a\)/[\1]/2", "aba\n", "ab[a]\n")]
    [InlineData("s/a/X/2p;t;d", "a\naa\n", "aX\naX\n")]
    public Task OccurrenceIsCountedPerPatternSpace(string script, string input, string expected) =>
        CheckAsync(input, expected, script);

    [Theory]
    [InlineData("s/a|aa/X/g", "aaa\n", "XX\n")]
    [InlineData(@"s/(a)|(aa)/[\1][\2]/g", "zaaa\n", "z[][aa][a][]\n")]
    [InlineData("s/(|a)/X/g", "ab\n", "XbX\n")]
    public Task ExtendedAlternativesUseLongestMatch(string script, string input, string expected) =>
        CheckAsync(input, expected, "-E", script);

    [Theory]
    [InlineData("s/a/x/0")]
    [InlineData("s/a/x/gg")]
    [InlineData("s/a/x/pp")]
    [InlineData("s/a/x/2g3")]
    [InlineData("0p")]
    [InlineData("0,3p")]
    [InlineData("2,+p")]
    [InlineData("2~p")]
    public async Task InvalidScriptCannotStartAnEdit(string script)
    {
        var host = new MockFileSystem();
        host.AddFile("/input", "unchanged");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-i", script, "/input")));

        Assert.NotEqual(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.NotEmpty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.ResolutionBatches);
        Assert.Equal("unchanged", host.ReadFile("/input"));
    }

    private static async Task CheckAsync(string input, string expected, params string[] arguments)
    {
        var host = new MockFileSystem();
        host.AddFile("/input", input);
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", [.. arguments, "/input"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }
}
