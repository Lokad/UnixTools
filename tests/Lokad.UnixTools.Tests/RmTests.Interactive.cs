using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed partial class RmTests
{
    [Theory]
    [InlineData("z", "a")]
    [InlineData("a", "z")]
    public async Task RecursiveRepliesFollowHostListingOrder(string first, string second)
    {
        var host = new MockFileSystem
        {
            ListingOverride = _ => DirectoryListingResult.Success(
                [new(first, FilePathKind.File), new(second, FilePathKind.File)])
        };
        host.AddFile("/d/a", "a");
        host.AddFile("/d/z", "z");
        host.SetStandardInput("y\ny\nn\nn\n");
        var command = UnixToolRegistry.All.Factories["rm"](BuildInvocation("rm", "-ir", "d"));

        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.False(host.FileExists("/d/" + first));
        Assert.True(host.FileExists("/d/" + second));
        Assert.Contains($"remove regular file 'd/{first}'? rm: remove regular file 'd/{second}'?",
            host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-i", "no\n", true, true)]
    [InlineData("-ii", "", true, true)]
    [InlineData("-i -f", "n", false, false)]
    [InlineData("--force --interactive", "n", true, true)]
    [InlineData("-iI", "n", false, false)]
    [InlineData("-Iif", "n", false, false)]
    [InlineData("--interactive=yes", "y", true, false)]
    [InlineData("--interactive=al", "Y\n", true, false)]
    [InlineData("-i --interactive=no", "n", false, false)]
    [InlineData("--interactive=always --interactive=never -i", "n", true, true)]
    public async Task RemovalPromptModesInOrder(string flags, string reply, bool prompts, bool kept)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "data");
        host.SetStandardInput(reply);
        var command = Assert.IsType<Rm>(Rm.TryParse(BuildInvocation("rm", [.. flags.Split(' '), "a"])));

        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(kept, host.FileExists("/a"));
        Assert.Equal(prompts ? "rm: remove regular file 'a'? " : "", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(prompts ? reply.Length : 0, host.ReadBytesConsumed);
    }

    [Theory]
    [InlineData("--interactive=never", 1)]
    [InlineData("-f --interactive=none", 0)]
    [InlineData("--interactive=never -f", 0)]
    [InlineData("-fi --interactive=never", 1)]
    [InlineData("-fI", 1)]
    [InlineData("--interactive=nope -f", 1)]
    [InlineData("--interactive= -f", 1)]
    public async Task MissingOperandForceAndInvalidInteractiveModes(string flags, int status)
    {
        var host = new MockFileSystem();
        var command = Assert.IsAssignableFrom<IShellTool>(Rm.TryParse(BuildInvocation("rm", [.. flags.Split(' '), "missing"])));
        Assert.Equal(status, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(status == 0, host.GetOutput(FileDescriptor.StdErr).Length == 0);
        Assert.Equal(0, host.ReadCallCount);
    }

    [Theory]
    [InlineData("-I", 3, "", false)]
    [InlineData("--interactive=once", 4, "rm: remove 4 arguments? ", true)]
    [InlineData("-rI", 1, "rm: remove 1 argument recursively? ", true)]
    public async Task PromptOnceThreshold(string flags, int count, string message, bool kept)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("n\ny\n");
        var paths = new[] { "a", "b", "c", "d" }[..count];
        foreach (var path in paths)
            host.AddFile("/" + path, "data");
        var command = Assert.IsType<Rm>(Rm.TryParse(BuildInvocation("rm", [flags, .. paths])));
        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(message, host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(kept ? 2 : 0, host.ReadBytesConsumed);
        Assert.All(paths, path => Assert.Equal(kept, host.FileExists("/" + path)));
    }

    [Theory]
    [InlineData("n\ny\n", 2, true, true)]
    [InlineData("y\ny\nn\ny\n", 6, false, true)]
    [InlineData("y\ny\ny\nn\n", 6, false, false)]
    public async Task RecursiveConfirmationSeparatesDescentFileAndDirectory(string reply, int consumed, bool file, bool dir)
    {
        var host = new MockFileSystem();
        host.SetStandardInput(reply);
        host.AddFile("/d/a", "data");
        var command = Assert.IsType<Rm>(Rm.TryParse(BuildInvocation("rm", "-ri", "d")));

        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(file, host.FileExists("/d/a"));
        Assert.Equal(dir, await DirectoryExistsAsync(host, "/d"));
        Assert.Equal("rm: descend into directory 'd'? " +
            (file ? "" : "rm: remove regular file 'd/a'? rm: remove directory 'd'? "), host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(consumed, host.ReadBytesConsumed);
    }

    [Theory]
    [InlineData("-di")]
    [InlineData("-id")]
    [InlineData("--interactive=always --dir")]
    [InlineData("-d --interactive=always")]
    public async Task NonemptyDirectoryFailsWithoutConsumingTheNextConfirmation(string flags)
    {
        var host = new MockFileSystem();
        host.AddFile("/d/child", "keep");
        host.AddDirectory("/empty");
        host.SetStandardInput("y\nn\n");
        var command = Assert.IsType<Rm>(Rm.TryParse(BuildInvocation("rm", [.. flags.Split(' '), "d", "empty"])));

        Assert.Equal(1, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("rm: cannot remove 'd': Is a directory\nrm: remove directory 'empty'? ", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(2, host.ReadBytesConsumed);
        Assert.True(host.FileExists("/d/child"));
        Assert.False(await DirectoryExistsAsync(host, "/empty"));
    }

    [Fact]
    public async Task FailedQuestionCannotAuthorizeRemoval()
    {
        var host = new MockFileSystem { AppendError = new OperationError("write failed\n") };
        host.SetStandardInput("y\n");
        host.AddFile("/a", "data");
        var command = Assert.IsType<Rm>(Rm.TryParse(BuildInvocation("rm", "-i", "a")));
        Assert.Equal(1, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(0, host.ReadCallCount);
        Assert.True(host.FileExists("/a"));
    }
}
