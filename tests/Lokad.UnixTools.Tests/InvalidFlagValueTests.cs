using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed class InvalidFlagValueTests
{
    [Theory]
    [InlineData("rm --recursive=false d", 1)]
    [InlineData("rm -f --force=false a", 1)]
    [InlineData("mkdir --parents=false z", 1)]
    [InlineData("rmdir --parents=false empty", 1)]
    [InlineData("cp -f=false a out", 1)]
    [InlineData("mv -n=false a out", 1)]
    [InlineData("du --bytes=false a", 1)]
    [InlineData("sed --silent=false -i s/a/b/ a", 1)]
    [InlineData("sed -i --sandbox=false s/a/b/ a", 1)]
    [InlineData("tar --extract=false -f t a", 64)]
    [InlineData("tar -cf out --verbose=false a", 64)]
    [InlineData("iconv --silent=false -o out a", 64)]
    [InlineData("find d -delete -bogus", 1)]
    [InlineData("find d -name sub -prune -o -delete", 1)]
    public async Task UsageErrorLeavesInputsAndDestinationsUntouched(string command, int expected)
    {
        var host = new MockFileSystem
        {
            BeforeDeleteDirectory = _ => Assert.Fail("Unexpected rmdir"),
            CreateDirectoryOverride = _ => throw new InvalidOperationException("Unexpected mkdir"),
            BeforeWritableOpen = _ => Assert.Fail("Unexpected writable open"),
            BeforeFileTransfer = _ => Assert.Fail("Unexpected file transfer")
        };
        host.AddFile("/a", "a\n");
        host.AddFile("/d/sub/item", "child");
        host.AddDirectory("/empty");
        host.AddFile("/out", "original");
        var words = command.Split(' ');
        var tool = UnixToolRegistry.All.Factories[words[0]](BuildInvocation(words[0], words[1..]));
        Assert.Equal(expected, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.ResolutionBatches);
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.NotEmpty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal("a\n", host.ReadFile("/a"));
        Assert.Equal("original", host.ReadFile("/out"));
        Assert.Equal("child", host.ReadFile("/d/sub/item"));
        Assert.Equal(0, host.OpenFileCount);
    }
}
