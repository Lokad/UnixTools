using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed partial class CpTests
{
    [Fact]
    public async Task Cp_CopiesFile()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/source.txt", "hello\n");

        var tool = Assert.IsType<Cp>(Cp.TryParse(BuildInvocation("cp", "/source.txt", "/dest.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("hello\n", fileSystem.ReadFile("/dest.txt"));
    }

    [Fact]
    public async Task Cp_CopiesFileIntoDirectory()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/dir");
        fileSystem.AddFile("/source.txt", "content\n");

        var tool = Assert.IsType<Cp>(Cp.TryParse(BuildInvocation("cp", "/source.txt", "/dir")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("content\n", fileSystem.ReadFile("/dir/source.txt"));
    }

    [Fact]
    public async Task Cp_CopiesDirectoryRecursively()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/src");
        fileSystem.AddFile("/src/one.txt", "one\n");
        fileSystem.AddDirectory("/src/sub");
        fileSystem.AddFile("/src/sub/two.txt", "two\n");

        var tool = Assert.IsType<Cp>(Cp.TryParse(BuildInvocation("cp", "-r", "/src", "/dest")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("one\n", fileSystem.ReadFile("/dest/one.txt"));
        Assert.Equal("two\n", fileSystem.ReadFile("/dest/sub/two.txt"));
    }

    [Fact]
    public async Task Cp_TracksInitialSourceContentInDiff()
    {
        var root = TreeSource.Source(TreeSource.File("source.txt", "hello\n"u8.ToArray(), DateTimeOffset.UnixEpoch));
        await using var host = new BasicShellHost(root, StandardShellTools.Registry, store: new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));

        var tool = Assert.IsType<Cp>(Cp.TryParse(BuildInvocation("cp", "/source.txt", "/dest.txt")));
        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(0, exitCode);

        var diff = host.FileTree.GetDiff();
        Assert.Contains(diff.Changes, change =>
            change.Kind == TreeChangeKind.FileCreated
            && string.Equals(change.Path.Path, "/dest.txt", StringComparison.Ordinal)
            && change.ContentSource.Kind == DiffContentSourceKind.InitialPath
            && string.Equals(change.ContentSource.InitialPath, "/source.txt", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Cp_TracksNewSourceContentAsInline()
    {
        var root = TreeSource.Empty();
        await using var host = new BasicShellHost(root, StandardShellTools.Registry, store: new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));

        var path = new FilePathLookup(new ShellPath("/new.txt"), FileLinkFollowing.Follow);
        Assert.True(await host.WriteFileAsync(path, "hello\n", CancellationToken.None));

        var tool = Assert.IsType<Cp>(Cp.TryParse(BuildInvocation("cp", "/new.txt", "/copy.txt")));
        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(0, exitCode);

        var diff = host.FileTree.GetDiff();
        Assert.Contains(diff.Changes, change =>
            change.Kind == TreeChangeKind.FileCreated
            && string.Equals(change.Path.Path, "/copy.txt", StringComparison.Ordinal)
            && change.ContentSource.Kind == DiffContentSourceKind.Inline
            && change.ContentSource.InlineContent.Span.SequenceEqual("hello\n"u8));
    }
}
