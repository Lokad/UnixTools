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
        Assert.Equal("hello\n", await ReadFileAsync(fileSystem, "/dest.txt"));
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
        Assert.Equal("content\n", await ReadFileAsync(fileSystem, "/dir/source.txt"));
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
        Assert.Equal("one\n", await ReadFileAsync(fileSystem, "/dest/one.txt"));
        Assert.Equal("two\n", await ReadFileAsync(fileSystem, "/dest/sub/two.txt"));
    }

    [Fact]
    public async Task Cp_TracksInitialSourceContentInDiff()
    {
        var root = TreeSource.Source(TreeSource.File("source.txt", Utf8Bytes("hello\n"), DateTimeOffset.UnixEpoch));
        var host = new BasicShellHost(root, StandardShellTools.Registry, store: new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));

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
        var host = new BasicShellHost(root, StandardShellTools.Registry, store: new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));

        var descriptor = (await host.OpenWritableFileAsync(new FilePathLookup(new ShellPath("/new.txt"), FileLinkFollowing.Follow), WritableFileOpenMode.WriteTruncate, FileCreationMode.OpenOrCreate, FileWriteRetention.AllowInMemory, CancellationToken.None)).FileDescriptor;
        Assert.NotNull(descriptor);
        Assert.False((await host.WriteAsync(descriptor.Value, Utf8Bytes("hello\n"), CancellationToken.None)).IsError);
        await host.CloseDescriptorAsync(descriptor.Value);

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
