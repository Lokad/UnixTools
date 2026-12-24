using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed class GnuOptionTests
{
    [Theory]
    [InlineData("cat")]
    [InlineData("head")]
    [InlineData("nl")]
    [InlineData("tail")]
    [InlineData("tee")]
    [InlineData("uniq")]
    [InlineData("wc")]
    public async Task HelpStopsAtItsPosition(string command)
    {
        var once = await Run("--help");
        Assert.Equal(0, once.Status);
        Assert.Contains(command, once.Output);
        Assert.Empty(once.Error);
        Assert.Equal(once, await Run("--help", "--help"));
        Assert.Equal(once, await Run("--help", "--bogus"));
        var invalid = await Run("--bogus", "--help");
        Assert.NotEmpty(invalid.Error);
        Assert.Equal(command == "nl" ? 0 : 1, invalid.Status);
        Assert.Equal(command == "nl" ? once.Output : "", invalid.Output);
        var literal = await Run("--", "--help");
        Assert.Equal(0, literal.Status);
        Assert.DoesNotContain("Usage", literal.Output);
        if (command == "wc")
            Assert.Equal("1 1 2 --help\n", literal.Output);
        else
            Assert.DoesNotContain("--help", literal.Output);

        async Task<(int Status, string Output, string Error)> Run(params string[] args)
        {
            var host = new MockFileSystem();
            host.AddFile("/--help", "x\n");
            var tool = UnixToolRegistry.All.Factories[command](BuildInvocation(command, args));
            var status = await tool.ExecuteAsync(host, CancellationToken.None);
            Assert.Equal(0, host.OpenFileCount);
            return (status, host.GetOutput(FileDescriptor.StdOut), host.GetOutput(FileDescriptor.StdErr));
        }
    }

    [Theory]
    [InlineData("cut --byt=1", "b\na\n", 0)]
    [InlineData("wc --lin", "2\n", 0)]
    [InlineData("sort --rev", "bb\naa\n", 0)]
    [InlineData("head --li=1", "bb\n", 0)]
    [InlineData("tail --by 3", "aa\n", 0)]
    [InlineData("diff --br a b", "Files a and b differ\n", 1)]
    [InlineData("grep -F --cou a", "1\n", 0)]
    [InlineData("sed --qui 1p", "bb\n", 0)]
    [InlineData("sed --zero-t p", "bb\naa\n\0bb\naa\n", 0)]
    [InlineData("cat --num", "", 1)]
    [InlineData("sort --ver", "", 2)]
    [InlineData("cat --number", "     1\tbb\n     2\taa\n", 0)]
    [InlineData("cat -- --number-n", "literal", 0)]
    [InlineData("cut -f1,2 -d: --output-del --byt fields", "a--bytb\n", 0)]
    [InlineData("grep -F -e --cou -- --number-n", "", 1)]
    [InlineData("tail --s", "", 1)]
    public async Task PrefixesRespectOptionAndValueBoundaries(string command, string output, int status)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("bb\naa\n");
        host.AddFile("/a", "a\n");
        host.AddFile("/b", "b\n");
        host.AddFile("/--number-n", "literal");
        host.AddFile("/fields", "a:b\n");
        var words = command.Split(' ');
        var tool = UnixToolRegistry.All.Factories[words[0]](BuildInvocation(words[0], words[1..]));
        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(status > 1 || command is "cat --num" or "tail --s", host.GetOutput(FileDescriptor.StdErr).Length > 0);
        Assert.Equal(0, host.OpenFileCount);
    }
}
