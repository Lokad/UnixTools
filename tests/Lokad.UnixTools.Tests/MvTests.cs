using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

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
        Assert.False(await FileExistsAsync(fileSystem, "/source.txt"));
        Assert.Equal("hello\n", await ReadFileAsync(fileSystem, "/dest.txt"));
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
        Assert.Equal("one\n", await ReadFileAsync(fileSystem, "/dest/src/one.txt"));
    }

    [Fact]
    public async Task Mv_TracksInitialSourceContentInDiff()
    {
        var root = TreeSource.Source(TreeSource.File("source.txt", Utf8Bytes("hello\n"), DateTimeOffset.UnixEpoch));
        var host = new BasicShellHost(root, StandardShellTools.Registry, store: new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));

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
        var host = new BasicShellHost(root, StandardShellTools.Registry, store: new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));

        var descriptor = (await host.OpenWritableFileAsync(new FilePathLookup(new ShellPath("/new.txt"), FileLinkFollowing.Follow), WritableFileOpenMode.WriteTruncate, FileCreationMode.OpenOrCreate, FileWriteRetention.AllowInMemory, CancellationToken.None)).FileDescriptor;
        Assert.NotNull(descriptor);
        Assert.False((await host.WriteAsync(descriptor.Value, Utf8Bytes("hello\n"), CancellationToken.None)).IsError);
        await host.CloseDescriptorAsync(descriptor.Value);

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
        Assert.False(await FileExistsAsync(fileSystem, "/source.txt"));
        Assert.Equal("hello\n", await ReadFileAsync(fileSystem, "/dest.txt"));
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
        Assert.True(await FileExistsAsync(fileSystem, "/source.txt"));
        Assert.Equal("old\n", await ReadFileAsync(fileSystem, "/dest.txt"));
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
        Assert.True(await FileExistsAsync(fileSystem, "/src/one.txt"));
        Assert.Equal("old-one\n", await ReadFileAsync(fileSystem, "/dst/one.txt"));
        Assert.False(await FileExistsAsync(fileSystem, "/src/two.txt"));
        Assert.Equal("new-two\n", await ReadFileAsync(fileSystem, "/dst/two.txt"));
    }

    /// <summary>
    /// Checks whether a file exists in the mock filesystem.
    /// </summary>
    private static async Task<bool> FileExistsAsync(MockFileSystem fileSystem, string path)
    {
        return await fileSystem.GetPathKindAsync(new FilePathLookup(new ShellPath(path), FileLinkFollowing.Follow), CancellationToken.None)
            == FilePathKind.File;
    }

    /// <summary>
    /// Checks whether a directory exists in the mock filesystem.
    /// </summary>
    private static async Task<bool> DirectoryExistsAsync(MockFileSystem fileSystem, string path)
    {
        return await fileSystem.GetPathKindAsync(new FilePathLookup(new ShellPath(path), FileLinkFollowing.Follow), CancellationToken.None)
            == FilePathKind.Directory;
    }

    /// <summary>
    /// Reads a file from the mock filesystem as UTF-8 text for assertions.
    /// </summary>
    private static async Task<string> ReadFileAsync(MockFileSystem fileSystem, string path)
    {
        var descriptor = (await fileSystem.OpenFileAsync(new FilePathLookup(new ShellPath(path), FileLinkFollowing.Follow), CancellationToken.None)).FileDescriptor;
        Assert.NotNull(descriptor);
        var buffer = ByteMemoryBuilder.CreateUnaccounted(256);
        while (true)
        {
            var result = await fileSystem.ReadLineAsync(descriptor.Value, CancellationToken.None);
            result.ThrowIfError();

            buffer.Append(result.Content);
            if (result.ReachedEoF)
                break;
        }

        await fileSystem.CloseDescriptorAsync(descriptor.Value);
        return Encoding.UTF8.GetString(buffer.ToMemory().Span);
    }

    /// <summary>
    /// Builds a command invocation with UTF-8 encoded arguments for tool tests.
    /// </summary>
    private static CommandInvocation BuildInvocation(string command, params string[] arguments)
    {
        var argumentBytes = new List<string>(arguments.Length);
        for (var index = 0; index < arguments.Length; index++)
        {
            argumentBytes.Add(arguments[index]);
        }

        return new CommandInvocation(command, argumentBytes.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
    }

    private static byte[] Utf8Bytes(string value)
    {
        return Encoding.UTF8.GetBytes(value);
    }
}
