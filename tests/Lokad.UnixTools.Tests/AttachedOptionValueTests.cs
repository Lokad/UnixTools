using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed class AttachedOptionValueTests
{
    [Theory]
    [InlineData("cut -d= -f2", "b:c\n")]
    [InlineData("cut -d = -f2", "b:c\n")]
    [InlineData("cut --delimiter== -f2", "b:c\n")]
    [InlineData("cut -sd= -f1,2 -O+ -O=", "a=b:c\n")]
    [InlineData("cut -d = -f1,2 -O+ -O=", "a=b:c\n")]
    [InlineData("cut -d = -f1,2 -O= -O+", "a+b:c\n")]
    [InlineData("cut -d = -f1,2 -O+ -O =", "a=b:c\n")]
    [InlineData("cut -d= -f1,2 -O -O=", "a-O=b:c\n")]
    [InlineData("seq -s= 3", "1=2=3\n")]
    [InlineData("seq -s= -s= 3", "1=2=3\n")]
    [InlineData("seq -s+ -s= 3", "1=2=3\n")]
    [InlineData("seq -s= -s+ 3", "1+2+3\n")]
    [InlineData("seq -s= -s+ -s= 3", "1=2=3\n")]
    [InlineData("seq -f=%g 3", "=1\n=2\n=3\n")]
    [InlineData("seq --separator=-s= 3", "1-s=2-s=3\n")]
    [InlineData("column -t -s=", "a  b:c\n")]
    [InlineData("column -t -s: -o+ -o=", "a=b=c\n")]
    [InlineData("column -t -s: -o= -o+", "a=b+c\n")]
    [InlineData("column -t -s: -N=name,value", "=name  value\na=b    c\n")]
    [InlineData("column -t -s: -o -s=", "a=b-s=c\n")]
    [InlineData("nl -s=", "     1=a=b:c\n")]
    public async Task AttachedEqualsIsTheFirstValueCharacter(string command, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("a=b:c\n");
        Assert.Equal(0, await RunAsync(host, command));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("join -t= a b", "k=1=2\n")]
    [InlineData("paste -d= a b", "k=1=k=2\n")]
    [InlineData("stat -c=%s a", "=4\n")]
    [InlineData("stat -c %s -- -c=opt", "1\n")]
    [InlineData("ls -I=a d", "a\nb\n")]
    [InlineData("du -b -X=list d", "3\td\n")]
    [InlineData("date -f=dates +%s", "42\n")]
    public async Task DistinguishCompetingFilesAndSeparators(string command, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "k=1\n");
        host.AddFile("/b", "k=2\n");
        host.AddFile("/-c=opt", "!");
        host.AddFile("/d/a", "a");
        host.AddFile("/d/b", "bb");
        host.AddFile("/d/=a", "ccc");
        host.AddFile("/list", "a\n");
        host.AddFile("/=list", "=a\n");
        host.AddFile("/dates", "@7\n");
        host.AddFile("/=dates", "@42\n");
        Assert.Equal(0, await RunAsync(host, command));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("cut -d=: -f1", 1)]
    [InlineData("cut -f=2", 1)]
    [InlineData("cut -c=2", 1)]
    [InlineData("cut -b=2", 1)]
    [InlineData("date -d=@0 +%s", 1)]
    [InlineData("du -B=1 a", 1)]
    [InlineData("fold -w=2", 1)]
    [InlineData("nl -w=1", 1)]
    [InlineData("uniq -w=1", 1)]
    [InlineData("diff -U=0 a b", 2)]
    [InlineData("diff -U=1 a b", 2)]
    [InlineData("sdiff -w=10 a b", 2)]
    public async Task AttachedEqualsIsInvalidForNumericValues(string command, int status)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "first\n");
        host.AddFile("/b", "second\n");
        host.SetStandardInput("a=b:c\n");
        Assert.Equal(status, await RunAsync(host, command));
        Assert.NotEmpty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal(0, host.ReadCallCount);
        Assert.Equal(0, host.OpenFileCount);
    }

    private static Task<int> RunAsync(MockFileSystem host, string command)
    {
        var words = command.Split(' ');
        var invocation = BuildInvocation(words[0], words[1..]);
        return UnixToolRegistry.All.Factories[words[0]](invocation).ExecuteAsync(host, CancellationToken.None);
    }
}
