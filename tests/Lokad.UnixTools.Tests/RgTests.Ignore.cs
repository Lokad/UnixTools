using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools.Rg;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(true, "--no-ignore-parent", "--no-ignore-global")]
    [InlineData(true, "--no-ignore-exclude", "--ignore-exclude")]
    [InlineData(false, "--ignore-exclude", "--no-ignore-exclude")]
    [InlineData(false, "--no-ignore-exclude", "--ignore-exclude", "--no-ignore-exclude")]
    [InlineData(false, "--no-ignore-vcs", "--ignore-exclude")]
    [InlineData(false, "--no-ignore-exclude", "--ignore-vcs")]
    [InlineData(false, "--no-ignore", "--ignore-exclude")]
    [InlineData(false, "--no-ignore", "--ignore-vcs")]
    [InlineData(false, "-u", "--ignore-vcs")]
    [InlineData(true, "--no-ignore", "--ignore-vcs", "--ignore-exclude")]
    [InlineData(true, "--no-ignore-exclude", "--ignore")]
    public async Task RepositoryExcludesAreRootRelativeAndLowerPriorityThanGitIgnore(bool active, params string[] options)
    {
        var memory = new MemoryGovernor(1024 * 1024);
        var host = new MockFileSystem { MemoryBudget = memory };
        host.AddFile("/.git/info/exclude", "b\n");
        host.AddFile("/d/.git/info/exclude", "keep\nlog\n/sub/drop\n");
        host.AddFile("/d/.gitignore", "!keep\n");
        foreach (var name in new[] { "b", "keep", "log", "sub/drop" })
            host.AddFile("/d/" + name, "data");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            ["--files", "--sort=path", .. options, "d"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(active ? "d/b\nd/keep\n" : "d/b\nd/keep\nd/log\nd/sub/drop\n", host.GetOutput(FileDescriptor.StdOut));
        var probes = host.ResolutionBatches.SelectMany(batch => batch).Where(path => path.Path.EndsWith("/exclude", StringComparison.Ordinal));
        Assert.Equal(active ? ["/d/.git/info/exclude"] : Array.Empty<string>(), probes.Select(path => path.Path));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, memory.ReservedBytes);
    }

    [Theory]
    [InlineData(0, FilePathKind.SymbolicLink)]
    [InlineData(0, FilePathKind.File)]
    [InlineData(1, FilePathKind.SymbolicLink)]
    [InlineData(2, FilePathKind.SymbolicLink)]
    [InlineData(2, FilePathKind.Fifo)]
    public async Task ImplicitExcludesDoNotFollowControlLinksOrOpenStreams(int depth, FilePathKind kind)
    {
        var files = new MockFileSystem { AfterReadOpen = _ => throw new InvalidOperationException("Unexpected open") };
        var host = new TestOperationVisitor([]) { FileHost = files };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        host.EnqueueDirectoryEntries([new DirectoryEntry(".git", depth == 0 ? kind : FilePathKind.Directory),
            new DirectoryEntry("data", FilePathKind.File)]);
        if (depth >= 1)
            host.EnqueuePathInfo(FilePathInfo.FromKind(depth == 1 ? kind : FilePathKind.Directory));
        if (depth >= 2)
            host.EnqueuePathInfo(FilePathInfo.FromKind(kind));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--files", "d")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("d/data\n", files.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(depth + 1, host.PathInfoRequests.Count);
        Assert.All(host.PathInfoRequests.Skip(1), lookup => Assert.Equal(FileLinkFollowing.NoFollow, lookup.LinkFollowing));
    }

    [Theory]
    [InlineData(true, "--ignore-messages")]
    [InlineData(false, "--no-ignore-messages")]
    [InlineData(true, "--no-ignore-messages", "--ignore-messages")]
    [InlineData(false, "--no-ignore-messages", "--ignore-messages", "--no-ignore-messages")]
    [InlineData(false, "--no-ignore-messages", "--messages")]
    public async Task IgnoreWarningsAreIndependentOfInputErrors(bool warning, params string[] flags)
    {
        var host = new MockFileSystem();
        host.AddFile("/.ignore", "d/data\n");
        host.AddFile("/d/data", "");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            ["--files", "--ignore-file=missing", .. flags, "d", "absent"])));
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("d/data\n", host.GetOutput(FileDescriptor.StdOut));
        var errors = host.GetOutput(FileDescriptor.StdErr);
        Assert.Equal(warning, errors.Contains("missing", StringComparison.Ordinal));
        Assert.Contains("absent", errors);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("--no-messages", "--ignore-messages")]
    [InlineData("--ignore-messages", "--no-messages")]
    public async Task GeneralSilenceOverridesRequestedIgnoreWarnings(string first, string last)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "data");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            "--files", "--ignore-file=missing", first, last, "a")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("a\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task FailedExcludeReadSkipsSubtreeAndReleasesResources()
    {
        var memory = new MemoryGovernor(1024 * 1024);
        var host = new MockFileSystem { MemoryBudget = memory };
        host.AddFile("/d/.git/info/exclude", "secret\n");
        host.AddReadOpenError("/d/.git/info/exclude", "denied\n");
        host.AddFile("/d/secret", "private");
        host.AddFile("/other", "data");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--files", "d", "other")));
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("other\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("d/.git/info/exclude", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, memory.ReservedBytes);
    }

    [Theory]
    [InlineData("d/c.log\n", "--no-ignore-parent")]
    [InlineData("d/c.log\n", "--no-ignore-parent", "--no-ignore-parent")]
    [InlineData("d/c.log\n", "--ignore", "--no-ignore-parent")]
    [InlineData("d/b.txt\nd/c.log\n", "--no-ignore-parent", "--no-ignore")]
    [InlineData("d/b.txt\nd/c.log\n", "--no-ignore", "--no-ignore-parent")]
    public async Task NoIgnoreParentKeepsControlFileProbesInsideTheSearchRoot(string expected, params string[] options)
    {
        var host = new MockFileSystem();
        host.AddFile("/.ignore", "d/c.log\n");
        host.AddFile("/d/.ignore", "b.txt\n");
        host.AddFile("/d/c.log", "");
        host.AddFile("/d/b.txt", "");
        host.AfterReadOpen = path =>
        {
            Assert.Equal("/d/.ignore", path.Path);
            return Task.CompletedTask;
        };
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            ["--files", "--sort=path", .. options, "d"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.DoesNotContain(host.ResolutionBatches.SelectMany(batch => batch), path => path.Path == "/.ignore");
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("d/A\nd/B\nd/C\n", "--unrestricted")]
    [InlineData("d/.ignore\nd/A\nd/B\nd/C\n", "--unrestricted", "--unrestricted")]
    [InlineData("d/.ignore\nd/A\nd/B\nd/C\n", "--unrestricted", "-u")]
    [InlineData("d/.ignore\nd/A\nd/B\nd/C\n", "-u", "--unrestricted")]
    [InlineData("d/B\n", "--ignore-file-case-insensitive")]
    [InlineData("d/B\n", "--ignore-file-case-insensitive", "--ignore-file-case-insensitive")]
    [InlineData("d/A\nd/B\n", "--ignore-file-case-insensitive", "--no-ignore-file-case-insensitive")]
    [InlineData("d/B\n", "--no-ignore-file-case-insensitive", "--ignore-file-case-insensitive")]
    [InlineData("d/B\n", "--ignore-file-case-insensitive", "--no-ignore-file-case-insensitive", "--ignore-file-case-insensitive")]
    [InlineData("d/B\n", "--ignore-file-case-insensitive", "--ignore-file=list")]
    public async Task LocalIgnoreCaseAndUnrestrictedFlagsRespectOrder(string expected, params string[] options)
    {
        var host = new MockFileSystem();
        host.AddFile("/d/.ignore", "a\nC\n");
        host.AddFile("/list", "b\n");
        foreach (var name in new[] { "A", "B", "C" })
            host.AddFile("/d/" + name, "");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            ["--files", "--sort=path", .. options, "d"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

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

    [Theory]
    [InlineData("dir/b\ndir/c\n", "--ignore-file=p")]
    [InlineData("dir/a\ndir/b\n", "--ignore-file=p", "--ignore-file", "q")]
    [InlineData("dir/b\n", "--ignore-file=q", "--ignore-file=p")]
    [InlineData("dir/c\n", "--ignore-file=p", "--no-ignore")]
    [InlineData("dir/a\n", "--ignore-file=p", "-g", "a")]
    [InlineData("dir/a\ndir/b\ndir/c\n", "--ignore-file=p", "--no-ignore-files")]
    [InlineData("dir/b\ndir/c\n", "--no-ignore-files", "--ignore-file=p", "--ignore-files")]
    [InlineData("dir/b\ndir/c\n", "--ignore-file=relative")]
    [InlineData("dir/a\ndir/b\ndir/c\n", "--ignore-file=anchored")]
    public async Task ExplicitIgnoreFilesRespectCommandOrderAndLocalPriority(string output, params string[] flags)
    {
        var memory = new MemoryGovernor(1024 * 1024);
        var host = new MockFileSystem { MemoryBudget = memory };
        host.AddFile("/dir/a", "a");
        host.AddFile("/dir/b", "b");
        host.AddFile("/dir/c", "c");
        host.AddFile("/dir/.ignore", "!b\n");
        host.AddFile("/p", "a\nb\n");
        host.AddFile("/q", "!a\nc\n");
        host.AddFile("/relative", "dir/a\n");
        host.AddFile("/anchored", "/a\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            ["--files", "--sort=path", .. flags, "dir"])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, memory.ReservedBytes);
    }

    [Theory]
    [InlineData("..//outside", false)]
    [InlineData("deny", false)]
    [InlineData("close", false)]
    [InlineData("missing", true)]
    public async Task IgnoreReadErrorsPreserveHostBoundariesAndDescriptorOwnership(string name, bool missing)
    {
        var host = new MockFileSystem();
        host.AddFile("/dir/secret", "a");
        host.AddReadOpenError("/deny", "denied\n");
        host.AddFile("/close", "secret\n");
        host.AfterDescriptorClose = _ => new OperationError("failed\n");
        host.BeforeGetPathInfo = path => Assert.NotEqual("/outside", path.Path);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            "--files", "--ignore-file", name, "dir")));
        Assert.Equal(missing ? 0 : 2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(missing ? "dir/secret\n" : "", host.GetOutput(FileDescriptor.StdOut));
        Assert.NotEmpty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }
}
