using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class SearchContextTests
{
    [Theory]
    [InlineData("grep")]
    [InlineData("rg")]
    public async Task BeforeContextSurvivesWindowWrapAndLengthChanges(string command)
    {
        var budget = new MemoryGovernor(8 * 1024 * 1024);
        var host = new MockFileSystem { MemoryBudget = budget };
        host.AddFile("/input", "aaa\nbbb\nccc\nddd\nhit\n" + new string('x', 8192) + "\ny\nz\nw\nhit\n");
        var tool = UnixToolRegistry.All.Factories[command](
            BuildInvocation(command, "-F", "-B2", "hit", "/input"));

        var status = await tool.ExecuteAsync(host, CancellationToken.None);
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, status);
        Assert.Equal("ccc\nddd\nhit\n--\nz\nw\nhit\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public void ReuseIsLimitedToExactSizeEvictions()
    {
        var buffer = ContextBuffer.Copy("one"u8, null);
        Assert.Same(buffer, ContextBuffer.Copy("two"u8, buffer));
        Assert.True(buffer.AsSpan().SequenceEqual("two"u8));
        Assert.Single(ContextBuffer.Copy("x"u8, buffer));
        Assert.Equal(5, ContextBuffer.Copy("three"u8, buffer).Length);
    }
}
