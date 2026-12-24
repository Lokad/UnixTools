using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class GnuPathOptionTests
{
    [Theory]
    [InlineData("cp", "--re a b")]
    [InlineData("cp", "--p a b")]
    [InlineData("mv", "--no-c a b")]
    [InlineData("rm", "--ver a")]
    [InlineData("mkdir", "--v b")]
    public async Task AmbiguityIncludesOptionsOutsideTheHostContract(string command, string arguments)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "data");
        var tool = UnixToolRegistry.All.Factories[command](BuildInvocation(command, arguments.Split(' ')));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.NotEmpty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal("data", host.ReadFile("/a"));
        Assert.False(host.FileExists("/b"));
        Assert.Equal(FilePathKind.Missing, await host.GetPathKindAsync(
            new FilePathLookup(new ShellPath("/b"), FileLinkFollowing.Follow), CancellationToken.None));
    }

    [Theory]
    [InlineData("--rec --rec d target")]
    [InlineData("--recurs --tar=target d")]
    [InlineData("--rec --ta target d")]
    public async Task CopyExpandsNamesBeforeConsumingRequiredValues(string arguments)
    {
        var host = new MockFileSystem();
        host.AddFile("/d/a", "text");
        host.AddDirectory("/target");
        var tool = Assert.IsType<Cp>(Cp.TryParse(BuildInvocation("cp", arguments.Split(' '))));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("text", host.ReadFile("/target/d/a"));
    }

    [Theory]
    [InlineData("-t")]
    [InlineData("--ta")]
    public async Task OptionValuesRemainLiteral(string target)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "text");
        host.AddDirectory("/--rec");
        var tool = Assert.IsType<Cp>(Cp.TryParse(BuildInvocation("cp", target, "--rec", "a")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("text", host.ReadFile("/--rec/a"));
    }

    [Fact]
    public async Task ParentsAndModeAcceptPrefixes()
    {
        var host = new MockFileSystem();
        var tool = Assert.IsType<Mkdir>(Mkdir.TryParse(BuildInvocation("mkdir", "--par", "--mo=755", "a/b")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(FilePathKind.Directory, await host.GetPathKindAsync(
            new FilePathLookup(new ShellPath("/a/b"), FileLinkFollowing.Follow), CancellationToken.None));
    }

    [Fact]
    public async Task ForceDoesNotExpandNamesAfterDoubleDash()
    {
        var host = new MockFileSystem();
        host.AddFile("/--rec", "text");
        var tool = Assert.IsType<Rm>(Rm.TryParse(BuildInvocation("rm", "--fo", "missing", "--", "--rec")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.False(host.FileExists("/--rec"));
    }
}
