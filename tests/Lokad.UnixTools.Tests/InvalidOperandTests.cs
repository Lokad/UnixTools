using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Commands;

namespace Lokad.UnixTools.Tests;

public sealed class InvalidOperandTests
{
    [Theory]
    [InlineData("grep", 2, "-F", "a", "")]
    [InlineData("grep", 2, "-f", "", "a")]
    [InlineData("grep", 2, "-e", "a", "--exclude-from=a\tb", "a")]
    [InlineData("rg", 2, "-F", "a", "")]
    [InlineData("rg", 2, "-f", "", "a")]
    [InlineData("sed", 4, "-f", "", "a")]
    [InlineData("sed", 2, "-i.bak", "p", "")]
    [InlineData("head", 1, "")]
    [InlineData("tail", 1, "")]
    [InlineData("cat", 1, "")]
    [InlineData("du", 1, "--files0-from=a\tb")]
    [InlineData("du", 1, "-X", "")]
    [InlineData("file", 1, "-f", "")]
    [InlineData("file", 1, "--files-from=a\nb")]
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

    [Theory]
    [InlineData("head")]
    [InlineData("tail")]
    public async Task RejectedInputDoesNotDiscardOtherFilesOrConsumeStdin(string name)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "first\n");
        host.AddFile("/b", "second\n");
        host.SetStandardInput("unexpected\n");
        var factory = UnixToolRegistry.CreateAll(UnixToolOptions.Default).Factories[name];
        Assert.Equal(1, await factory(Invocation(name, ["a", "", "b"])).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("==> a <==\nfirst\n\n==> b <==\nsecond\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Contains(name, host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("p", "a\nb\n")]
    [InlineData("N;p", "a\nb\n")]
    public async Task SedReportsInvalidInputBetweenFilesEvenDuringLookahead(string script, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "a\n");
        host.AddFile("/b", "b\n");
        var factory = UnixToolRegistry.CreateAll(UnixToolOptions.Default).Factories["sed"];
        Assert.Equal(2, await factory(Invocation("sed", ["-n", script, "a", "", "b"])).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("sed: invalid input path\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    private static CommandInvocation Invocation(string name, string[] arguments) =>
        new(name, arguments.Select(ShellValue.FromText).ToArray(), ShellPath.Root, [], null, null, null);
}
