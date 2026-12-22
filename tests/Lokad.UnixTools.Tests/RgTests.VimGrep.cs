using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Tools.Rg;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    [Theory]
    [InlineData("--vimgrep", "<stdin>:1:1:aa\n<stdin>:1:2:aa\n<stdin>:2:1:a\n")]
    [InlineData("--vimgrep --vimgrep --heading", "<stdin>:1:1:aa\n<stdin>:1:2:aa\n<stdin>:2:1:a\n")]
    [InlineData("--vimgrep -I -N --no-column", "aa\naa\na\n")]
    [InlineData("-I -N --no-column --vimgrep", "aa\naa\na\n")]
    [InlineData("--vimgrep -bU", "<stdin>:1:1:0:aa\n<stdin>:1:2:1:aa\n<stdin>:2:1:3:a\n")]
    [InlineData("--vimgrep -I -o", "1:1:a\n1:2:a\n2:1:a\n")]
    [InlineData("--vimgrep -c", "<stdin>:2\n")]
    [InlineData("--vimgrep -v", "<stdin>:3:b\n")]
    [InlineData("--vimgrep -I -A1", "1:1:aa\n1:2:aa\n2:1:a\n3-b\n")]
    [InlineData("--vimgrep -I -m1", "1:1:aa\n1:2:aa\n")]
    [InlineData("--vimgrep -I -rXXX", "1:1:XXXXXX\n1:4:XXXXXX\n2:1:XXX\n")]
    [InlineData("--vimgrep -I -M2", "1:1:[Omitted long line with 2 matches]\n1:2:[Omitted long line with 2 matches]\n2:1:a\n")]
    public async Task Rg_VimGrepPrintsEachOccurrenceWithOverridablePrefixes(string flags, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("aa\na\nb\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", [.. flags.Split(' '), "a", "-"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("a\\na", "/input:1:4:0:éaa\n")]
    [InlineData("a\\na|a", "/input:1:3:0:éaa\n/input:1:4:0:éaa\n/input:2:3:5:axa\n")]
    public async Task Rg_VimGrepPrintsOnlyTheFirstLineOfAMultilineMatch(string pattern, string output)
    {
        var host = new MockFileSystem();
        host.AddFile("/input", "éaa\naxa\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--vimgrep", "-bU", pattern, "/input")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }
}
