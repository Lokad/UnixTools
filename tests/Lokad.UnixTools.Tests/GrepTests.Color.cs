using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public partial class GrepTests
{
    private const string Red = "\e[01;31m\e[K";
    private const string Reset = "\e[m\e[K";
    private const string Green = "\e[32m\e[K";
    private const string Cyan = "\e[36m\e[K";
    private const string Purple = "\e[35m\e[K";
    private const string Colon = Cyan + ":" + Reset;
    private const string Marked = Red + "a" + Reset;

    [Theory]
    [InlineData("--color=always", "c" + Marked + Marked + "t\n")]
    [InlineData("--color=never --colour=always", "c" + Marked + Marked + "t\n")]
    [InlineData("--color --colour=never --color=always", "c" + Marked + Marked + "t\n")]
    [InlineData("--color=always --colour=auto", "caat\n")]
    [InlineData("--color=always -o", Marked + "\n" + Marked + "\n")]
    [InlineData("--color=always -c", "1\n")]
    [InlineData("--color=always -q", "")]
    [InlineData("--color=always -l", Purple + "f" + Reset + "\n")]
    [InlineData("--color=always -Hc", Purple + "f" + Reset + Colon + "1\n")]
    [InlineData("--color=always -HnZ", Purple + "f" + Reset + "\0" + Green + "1" + Reset + Colon + "c" + Marked + Marked + "t\n")]
    [InlineData("--color=always -bo", Green + "1" + Reset + Colon + Marked + "\n" + Green + "2" + Reset + Colon + Marked + "\n")]
    public async Task ForcedColorsWrapMatchesAndPrefixesIndependently(string options, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/f", "caat\n");
        var tool = Options(options + " a f");
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("--color=always -C0", "a\nz\na\n", Marked + "\n" + Cyan + "--" + Reset + "\n" + Marked + "\n")]
    [InlineData("--color=always -v -C1", "a\nz\na\n", Marked + "\nz\n" + Marked + "\n")]
    [InlineData("--color=always -z", "a\nz\0b\0", Marked + "\nz\0")]
    public async Task ColorKeepsContextBoundariesAndRecordDelimiters(string options, string input, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput(input);
        Assert.Equal(0, await Options(options + " a").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("a+", "c" + Red + "aa" + Reset + "t\n")]
    [InlineData("^", "caat\n")]
    public async Task ColorUsesRegexRangesIncludingEmptyLineSelections(string pattern, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("caat\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "-E", "--color=always", pattern)));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task ColorPreservesLargeOnlyMatchesAndRawBytes()
    {
        var host = new MockFileSystem();
        var text = new string('a', 100000);
        host.SetStandardInputBytes([0xff, ..System.Text.Encoding.ASCII.GetBytes(text), 10]);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "-aoE", "--color", "a+")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(Red + text + Reset + "\n", host.GetOutput(FileDescriptor.StdOut));
    }
}
