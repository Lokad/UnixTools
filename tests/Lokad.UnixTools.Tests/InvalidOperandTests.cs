using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Commands;

namespace Lokad.UnixTools.Tests;

public sealed class InvalidOperandTests
{
    [Theory]
    [InlineData("tar", 2, "-tf", "")]
    [InlineData("tar", 2, "-cf", "", "a")]
    [InlineData("tar", 2, "-cf", "../archive", "a")]
    [InlineData("zip", 12, "-q", "out.zip", "")]
    [InlineData("zip", 12, "-u", "out.zip", "a", "a\tb")]
    [InlineData("zip", 18, "-MM", "out.zip", "a\nb")]
    [InlineData("unzip", 9, "-p", "")]
    [InlineData("unzip", 10, "-o", "-d", "", "out.zip")]
    [InlineData("unzip", 10, "-o", "-d", "../dst", "out.zip")]
    [InlineData("zipinfo", 9, "-1", "")]
    [InlineData("unzip", 9, "-Z1", "a\rb")]
    public async Task RejectedPathsReportFailureThroughTheRegistry(string name, int status, params string[] arguments)
    {
        var host = new MockFileSystem
        {
            BeforeWritableOpen = _ => Assert.Fail("Unexpected file creation"),
            CreateDirectoryOverride = _ => throw new InvalidOperationException("Unexpected directory creation")
        };
        host.AddFile("/a", "keep");
        host.AddFile("/out.zip", "sentinel");
        var factory = UnixToolRegistry.CreateAll(UnixToolOptions.Default).Factories[name];
        Assert.Equal(status, await factory(Invocation(name, arguments)).ExecuteAsync(host, CancellationToken.None));
        Assert.Contains(name, host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal("keep", host.ReadFile("/a"));
        Assert.Equal("sentinel", host.ReadFile("/out.zip"));
        Assert.Equal(0, host.OpenFileCount);
    }

    private static CommandInvocation Invocation(string name, string[] arguments) =>
        new(name, arguments.Select(ShellValue.FromText).ToArray(), ShellPath.Root, [], null, null, null);
}
