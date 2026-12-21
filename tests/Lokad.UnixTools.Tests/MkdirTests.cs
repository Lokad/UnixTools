using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class MkdirTests
{
    [Theory]
    [InlineData("-m999")]
    [InlineData("-m10000")]
    [InlineData("--mode=u+7")]
    [InlineData("-mug")]
    [InlineData("-mg+ur")]
    [InlineData("--mode=,a+x")]
    [InlineData("--mode=a+x,")]
    [InlineData("-mu+r,,g-w")]
    public async Task InvalidModeCannotCreateAnyDirectory(string option)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsType<Error>(Mkdir.TryParse(BuildInvocation("mkdir", "-p", "a/b", option, "c")));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("invalid mode", host.GetOutput(FileDescriptor.StdErr));
        Assert.False(await DirectoryExistsAsync(host, "/a"));
        Assert.False(await DirectoryExistsAsync(host, "/c"));
    }

    [Theory]
    [InlineData("-m0755")]
    [InlineData("--mode=00007777")]
    [InlineData("--mode=u=rwx,g=u,o-rwx")]
    [InlineData("-m+rX-w")]
    [InlineData("-m=0700")]
    public async Task RepeatedParentsAndFinalModeAreValidatedTogether(string option)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsType<Mkdir>(Mkdir.TryParse(BuildInvocation("mkdir", "-pp", "--parents", "-m999", option, "a/b")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.True(await DirectoryExistsAsync(host, "/a/b"));
    }

    [Theory]
    [InlineData(false, "/file/../new", 1)]
    [InlineData(true, "/file/../new", 1)]
    [InlineData(false, "/missing/../new", 1)]
    [InlineData(true, "/missing/../new", 0)]
    [InlineData(false, "/new/", 0)]
    [InlineData(false, "/new/.", 1)]
    [InlineData(true, "/new/.", 0)]
    public async Task Mkdir_PreservesTraversal(bool parents, string path, int exitCode)
    {
        var host = new MockFileSystem();
        host.AddFile("/file", "keep");
        var tool = Assert.IsType<Mkdir>(Mkdir.TryParse(BuildInvocation("mkdir", parents ? ["-p", path] : [path])));

        Assert.Equal(exitCode, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(exitCode == 0, await DirectoryExistsAsync(host, "/new"));
        Assert.Equal(parents && path.Contains("missing"), await DirectoryExistsAsync(host, "/missing"));
        Assert.Equal("keep", host.ReadFile("/file"));
    }

    [Theory]
    [InlineData(FileLinkFollowing.Follow)]
    [InlineData(FileLinkFollowing.NoFollow)]
    public async Task EnsureDirectory_PreservesTraversalAndUsesFinalLinkPolicyOnlyAtTheLeaf(FileLinkFollowing policy)
    {
        var inner = new TestOperationVisitor([])
        {
            DirectoryCreationOverride = _ => new DirectoryCreationResult.AlreadyExistsAsDirectory()
        };
        var host = new LoggingShellHost(inner);
        var path = new FilePathLookup(RawShellPath.Parse("/link/../new//"), ShellPath.Root, policy);

        Assert.Null(await host.EnsureDirectoryAsync(path, CancellationToken.None));

        Assert.Equal(new[] { "/link", "/link/..", path.Path }, inner.DirectoryCreationRequests.Select(p => p.Path));
        Assert.All(inner.DirectoryCreationRequests.Take(2), p => Assert.Equal(FileLinkFollowing.Follow, p.LinkFollowing));
        Assert.Same(path, inner.DirectoryCreationRequests[^1]);
        Assert.Empty(inner.PathInfoRequests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Mkdir_UsesTheExistingDirectoryOutcomeWithoutAnExistenceCheck(bool parents)
    {
        var host = new MockFileSystem();
        host.AddDirectory("/existing");
        var tool = Assert.IsType<Mkdir>(Mkdir.TryParse(BuildInvocation("mkdir", parents ? ["-p", "/existing"] : ["/existing"])));

        Assert.Equal(parents ? 0 : 1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(parents ? "" : "mkdir: /existing: File exists\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.PathInfoBatches);
    }

    [Fact]
    public async Task MkdirParents_DoesNotSuppressAFailureWhenTheDirectoryExists()
    {
        var host = new MockFileSystem
        {
            CreateDirectoryOverride = _ => new DirectoryCreationResult.Failed(new OperationError("Permission denied\n"))
        };
        host.AddDirectory("/existing");
        var tool = Assert.IsType<Mkdir>(Mkdir.TryParse(BuildInvocation("mkdir", "-p", "/existing")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("mkdir: /existing: Permission denied\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.PathInfoBatches);
    }

    [Theory]
    [InlineData("/missing/child", "No such file or directory\n")]
    [InlineData("/file/child", "Not a directory\n")]
    [InlineData("/file", "File exists\n")]
    [InlineData("/readonly/child", "Permission denied\n")]
    public async Task Mkdir_ReportsCreationFailures(string path, string message)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file", "keep");
        fileSystem.AddDirectory("/readonly", permission: FileTreePermission.ReadOnly);
        var tool = Assert.IsType<Mkdir>(Mkdir.TryParse(BuildInvocation("mkdir", path)));

        Assert.Equal(1, await tool.ExecuteAsync(fileSystem, CancellationToken.None));

        Assert.Equal($"mkdir: {path}: {message}", fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.False(await DirectoryExistsAsync(fileSystem, "/missing"));
        Assert.False(await DirectoryExistsAsync(fileSystem, "/readonly/child"));
        Assert.Equal("keep", fileSystem.ReadFile("/file"));
    }

    [Fact]
    public async Task Mkdir_CreatesDirectory()
    {
        var fileSystem = new MockFileSystem();

        var tool = Assert.IsType<Mkdir>(Mkdir.TryParse(BuildInvocation("mkdir", "/dir")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.True(await DirectoryExistsAsync(fileSystem, "/dir"));
    }

    [Fact]
    public async Task Mkdir_CreatesParentsWithP()
    {
        var fileSystem = new MockFileSystem();

        var tool = Assert.IsType<Mkdir>(Mkdir.TryParse(BuildInvocation("mkdir", "-p", "/a/b/c")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.True(await DirectoryExistsAsync(fileSystem, "/a"));
        Assert.True(await DirectoryExistsAsync(fileSystem, "/a/b"));
        Assert.True(await DirectoryExistsAsync(fileSystem, "/a/b/c"));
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
