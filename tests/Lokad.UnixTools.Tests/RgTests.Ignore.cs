using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools.Rg;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    [Theory]
    [InlineData("d/sub/b.txt\nd/sub/c.log\n", false)]
    [InlineData("d/sub/b.txt\n", true)]
    [InlineData("d/sub/b.txt\n", false, "--no-require-git")]
    [InlineData("d/sub/b.txt\nd/sub/c.log\n", true, "--no-ignore-vcs")]
    [InlineData("d/a.txt\nd/sub/a.txt\nd/sub/b.txt\n", true, "--no-ignore-dot")]
    [InlineData("d/sub/b.txt\nd/sub/c.log\n", true, "--no-ignore", "--ignore-dot")]
    [InlineData("d/sub/b.txt\n", true, "-u", "--ignore")]
    [InlineData("d/a.txt\nd/sub/a.txt\nd/sub/b.txt\n", true, "-g", "*.txt")]
    public async Task Rg_ScopesAndPrioritizesLocalIgnoreFiles(string expected, bool git, params string[] options)
    {
        var host = new MockFileSystem();
        if (git)
            host.AddDirectory("/d/.git");
        host.AddFile("/d/.gitignore", "*.log\n");
        host.AddFile("/d/.ignore", "*.txt\n");
        host.AddFile("/d/.rgignore", "a.txt\n");
        host.AddFile("/d/sub/.ignore", "!a.txt\n!b.txt\n");
        host.AddFile("/d/a.txt", "a");
        host.AddFile("/d/sub/a.txt", "a");
        host.AddFile("/d/sub/b.txt", "b");
        host.AddFile("/d/sub/c.log", "c");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            ["--files", "--sort=path", .. options, "d"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Rg_RelativeIgnorePathsAndNegationAreScopedToTheContainingDirectory()
    {
        var host = new MockFileSystem();
        host.AddFile("/d/.ignore", "# keep .visible\r\n!.visible\r\n/b.txt   \ncache/\n\\!name\n\\#name\n\\*.txt\n");
        host.AddFile("/d/sub/.ignore", "a.txt\n");
        foreach (var name in new[] { ".visible", "b.txt", "cache/file", "!name", "#name", "*.txt",
                     "sub/a.txt", "sub/b.txt", "other/a.txt" })
            host.AddFile("/d/" + name, "hit\n");
        var visited = new List<string>();
        host.BeforeListDirectory = path => visited.Add(path.Path);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            "--sort=path", "-F", "hit", "d", "d/b.txt")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("d/.visible:hit\nd/other/a.txt:hit\nd/sub/b.txt:hit\nd/b.txt:hit\n",
            host.GetOutput(FileDescriptor.StdOut));
        Assert.DoesNotContain("/d/cache", visited);
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-u")]
    [InlineData("--no-ignore")]
    [InlineData("--ignore", "--no-ignore")]
    public async Task Rg_NoIgnoreDoesNotReadControlFiles(params string[] options)
    {
        var host = new MockFileSystem();
        host.AddFile("/.ignore", "b.txt\n");
        host.AddFile("/b.txt", "");
        host.BeforeRead = () => Assert.Fail("Disabled ignore files must stay unread.");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", ["--files", .. options, "."])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("./b.txt\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("open")]
    [InlineData("close")]
    [InlineData("limit")]
    public async Task Rg_IncompleteRulesSuppressThatSubtreeAndReleaseMemory(string outcome)
    {
        var governor = new MemoryGovernor(512 * 1024);
        var host = new MockFileSystem { MemoryBudget = governor };
        host.AddFile("/d/.ignore", outcome == "limit" ? new string('\n', 4097) : "private\n");
        host.AddFile("/d/private", "hit\n");
        host.AddFile("/other", "hit\n");
        if (outcome == "open")
            host.AddReadOpenError("/d/.ignore", "denied\n");
        if (outcome == "close")
            host.AfterDescriptorClose = _ => new OperationError("failed\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--files", "d", "other")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("other\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("d/.ignore:", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, governor.ReservedBytes);
    }
}
