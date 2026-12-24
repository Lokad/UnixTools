using System.Text;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class GrepRecordTests
{
    [Theory]
    [InlineData("-C0", "a:a\n--\na:a\n")]
    [InlineData("-A1 -h", "a\n--\na\n")]
    [InlineData("-C0 -on", "a:1:a\n--\na:1:a\n")]
    [InlineData("-z -C0", "a:a\n\0--\na:a\n\0")]
    [InlineData("-Z -C0", "a\0a\n--\na\0a\n")]
    [InlineData("-C0 -c", "a:1\nempty:0\nb:0\na:1\n")]
    [InlineData("-A1 --no-group-separator --group-separator=+", "a:a\n+\na:a\n")]
    [InlineData("-C0 --no-group-separator", "a:a\na:a\n")]
    public async Task ContextSeparatesOutputGroupsAcrossInputs(string flags, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "a\n");
        host.AddFile("/b", "b\n");
        host.AddFile("/empty", "");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep", ["-F", ..flags.Split(' '), "a", "a", "empty", "b", "a"])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-C0")]
    [InlineData("-oC0")]
    public async Task ClosingASeparatorSuppressesTheNextFileAndRetiresAllOpens(string flags)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "a\n");
        host.BeforeAppend = (_, bytes, _) =>
        {
            if (bytes.Span.SequenceEqual("--\n"u8))
                host.AppendRemainsOpen = false;
        };
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep", "-F", flags, "a", "a", "a", "a")));
        Assert.Equal(141, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("a:a\n--\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    // GNU grep 3.12 with multibyte content, embedded LF, adjacent NULs and an unfinished record.
    [Theory]
    [InlineData("-Fzznb", "1:0:πx\nx\03:7:zxx\0")]
    [InlineData("-FzZnbH", "src\01:0:πx\nx\0src\03:7:zxx\0")]
    [InlineData("-Fzbnob", "1:2:x\01:4:x\03:8:x\03:9:x\0")]
    [InlineData("-Ezob", "2:x\04:x\08:x\09:x\0")]
    [InlineData("-Fznv", "2:\0")]
    [InlineData("-FzHcZ", "src\02\n")]
    [InlineData("-Fzl", "src\n")]
    [InlineData("-FzlZ", "src\0")]
    [InlineData("-Fbn", "1:0:πx\n2:4:x\0\0zxx\n")]
    public async Task RecordBoundariesAndOffsetsSurviveShortReads(string options, string expected)
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = 1 };
        host.SetStandardInput("πx\nx\0\0zxx");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep", options, "-a", "--label=src", "x")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(Encoding.UTF8.GetBytes(expected), host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task RegexByteOffsetUsesTheMatchedSliceEvenWithAnIdenticalEarlierSubstring()
    {
        var host = new MockFileSystem();
        host.SetStandardInput("éx xy xy\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep", "-Po", "--byte-offset", "x(?=y)")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("4:x\n7:x\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("1:0:x\0--\n4:6:x\0", "-C0")]
    [InlineData("1:0:x\02-2-a\0*\n4:6:x\0", "-A1", "--no-group-separator", "--group-separator=*")]
    [InlineData("1:0:x\0\n3-4-b\04:6:x\0", "-B1", "--group-separator=")]
    [InlineData("1:0:x\04:6:x\0", "-oA1", "--no-group-separator", "--group-separator=*", "--no-group-separator")]
    public async Task ContextSeparatorsRemainLfTerminated(string expected, params string[] options)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("x\0a\0b\0x");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation(
            "grep", ["-Fnb", "--null-data", .. options, "x"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(Encoding.UTF8.GetBytes(expected), host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }
}
