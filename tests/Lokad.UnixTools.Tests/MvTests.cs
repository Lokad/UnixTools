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

public sealed partial class MvTests
{
    [Fact]
    public async Task Mv_MovesFile()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/source.txt", "hello\n");

        var tool = Assert.IsType<Mv>(Mv.TryParse(BuildInvocation("mv", "/source.txt", "/dest.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.False(fileSystem.FileExists("/source.txt"));
        Assert.Equal("hello\n", fileSystem.ReadFile("/dest.txt"));
    }

    [Fact]
    public async Task Mv_MovesDirectoryIntoDestination()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/src");
        fileSystem.AddFile("/src/one.txt", "one\n");
        fileSystem.AddDirectory("/dest");

        var tool = Assert.IsType<Mv>(Mv.TryParse(BuildInvocation("mv", "/src", "/dest")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.False(await DirectoryExistsAsync(fileSystem, "/src"));
        Assert.Equal("one\n", fileSystem.ReadFile("/dest/src/one.txt"));
    }

    [Fact]
    public async Task Mv_TracksInitialSourceContentInDiff()
    {
        var root = TreeSource.Source(TreeSource.File("source.txt", "hello\n"u8.ToArray(), DateTimeOffset.UnixEpoch));
        await using var host = new BasicShellHost(root, StandardShellTools.Registry, store: new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));

        var tool = Assert.IsType<Mv>(Mv.TryParse(BuildInvocation("mv", "/source.txt", "/dest.txt")));
        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(0, exitCode);

        var diff = host.FileTree.GetDiff();
        Assert.Contains(diff.Changes, change =>
            change.Kind == TreeChangeKind.FileDeleted
            && string.Equals(change.Path.Path, "/source.txt", StringComparison.Ordinal));
        Assert.Contains(diff.Changes, change =>
            change.Kind == TreeChangeKind.FileCreated
            && string.Equals(change.Path.Path, "/dest.txt", StringComparison.Ordinal)
            && change.ContentSource.Kind == DiffContentSourceKind.InitialPath
            && string.Equals(change.ContentSource.InitialPath, "/source.txt", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Mv_TracksNewSourceContentAsInline()
    {
        var root = TreeSource.Empty();
        await using var host = new BasicShellHost(root, StandardShellTools.Registry, store: new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));

        var path = new FilePathLookup(new ShellPath("/new.txt"), FileLinkFollowing.Follow);
        Assert.True(await host.WriteFileAsync(path, "hello\n", CancellationToken.None));

        var tool = Assert.IsType<Mv>(Mv.TryParse(BuildInvocation("mv", "/new.txt", "/moved.txt")));
        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(0, exitCode);

        var diff = host.FileTree.GetDiff();
        Assert.Contains(diff.Changes, change =>
            change.Kind == TreeChangeKind.FileCreated
            && string.Equals(change.Path.Path, "/moved.txt", StringComparison.Ordinal)
            && change.ContentSource.Kind == DiffContentSourceKind.Inline
            && change.ContentSource.InlineContent.Span.SequenceEqual("hello\n"u8));
    }

    [Fact]
    public async Task Mv_NFlag_MovesFileWhenDestinationAbsent()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/source.txt", "hello\n");

        var tool = Assert.IsType<Mv>(Mv.TryParse(BuildInvocation("mv", "-n", "/source.txt", "/dest.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.False(fileSystem.FileExists("/source.txt"));
        Assert.Equal("hello\n", fileSystem.ReadFile("/dest.txt"));
    }

    [Fact]
    public async Task Mv_NFlag_DoesNotOverwriteExistingFile()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/source.txt", "new\n");
        fileSystem.AddFile("/dest.txt", "old\n");

        var tool = Assert.IsType<Mv>(Mv.TryParse(BuildInvocation("mv", "-n", "/source.txt", "/dest.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.True(fileSystem.FileExists("/source.txt"));
        Assert.Equal("old\n", fileSystem.ReadFile("/dest.txt"));
    }

    [Fact]
    public async Task Mv_NFlag_SkipsExistingTargetsInMultiFileMode()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/dst");
        fileSystem.AddFile("/src/one.txt", "new-one\n");
        fileSystem.AddFile("/src/two.txt", "new-two\n");
        fileSystem.AddFile("/dst/one.txt", "old-one\n");

        var tool = Assert.IsType<Mv>(Mv.TryParse(BuildInvocation("mv", "-n", "/src/one.txt", "/src/two.txt", "/dst")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.True(fileSystem.FileExists("/src/one.txt"));
        Assert.Equal("old-one\n", fileSystem.ReadFile("/dst/one.txt"));
        Assert.False(fileSystem.FileExists("/src/two.txt"));
        Assert.Equal("new-two\n", fileSystem.ReadFile("/dst/two.txt"));
    }

    /// <summary>
    /// Checks whether a directory exists in the mock filesystem.
    /// </summary>
    private static async Task<bool> DirectoryExistsAsync(MockFileSystem fileSystem, string path)
    {
        return await fileSystem.GetPathKindAsync(new FilePathLookup(new ShellPath(path), FileLinkFollowing.Follow), CancellationToken.None)
            == FilePathKind.Directory;
    }
}
