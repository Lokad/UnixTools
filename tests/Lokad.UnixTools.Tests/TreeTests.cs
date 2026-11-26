using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using ShellTreeTool = Lokad.UnixTools.Tools.Tree;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class TreeTests
{
    [Fact]
    public async Task Tree_DisappearingListedEntryKeepsZeroSize()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        var root = new FilePathInfo(FilePathKind.Directory,
            new FileMetadata(0, DateTimeOffset.UnixEpoch, FileAccessRights.Read | FileAccessRights.Write | FileAccessRights.Execute, null, null, specialModeBits: null, ownershipMatch: null, identity: null));
        host.EnqueuePathInfo(root);
        host.EnqueueDirectoryEntries([new DirectoryEntry("gone", FilePathKind.File)]);
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Missing, default));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(BuildInvocation("tree", "-h", "/")));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(2, host.Appends.Count);
        Assert.Equal("0 /\n"u8.ToArray(), host.Appends[0].Content);
        Assert.Equal("  0 gone\n"u8.ToArray(), host.Appends[1].Content);
        Assert.All(host.Appends, append => Assert.Equal(FileDescriptor.StdOut, append.Descriptor));
    }

    [Fact]
    public async Task Tree_ListsHierarchy()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/docs");
        fileSystem.AddFile("/docs/readme.txt", "readme");

        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(BuildInvocation("tree", "/")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("/\n  docs\n    readme.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Tree_LimitsDepth()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/docs");
        fileSystem.AddFile("/docs/readme.txt", "readme");

        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(BuildInvocation("tree", "-L", "1", "/")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("/\n  docs\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Tree_DirectoriesOnly()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/docs");
        fileSystem.AddFile("/docs/readme.txt", "readme");

        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(BuildInvocation("tree", "-d", "/")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("/\n  docs\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Tree_FullPath()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/docs");
        fileSystem.AddFile("/docs/readme.txt", "readme");

        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(BuildInvocation("tree", "-f", "/")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("/\n  /docs\n    /docs/readme.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Tree_IgnoresPatterns()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/docs");
        fileSystem.AddFile("/docs/readme.txt", "readme");

        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(BuildInvocation("tree", "-I", "docs", "/")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("/\n", fileSystem.GetOutput(FileDescriptor.StdOut));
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

    /// <summary>
    /// Passes through a string value for test inputs.
    /// </summary>
    private static string Utf8(string value) => value;
}
