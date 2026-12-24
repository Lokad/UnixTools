using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed partial class RmTests
{
    [Theory]
    [InlineData("-f", 0)]
    [InlineData("-if", 0)]
    [InlineData("--force", 0)]
    [InlineData("-v", 1)]
    public async Task EmptyNameIsMissingAndDoesNotBlockLaterRemovals(string option, int status)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "data");
        var tool = Assert.IsType<Rm>(Rm.TryParse(BuildInvocation("rm", option, "--", "", "a", "")));
        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.False(await FileExistsAsync(host, "/a"));
        const string missing = "rm: cannot remove '': No such file or directory\n";
        Assert.Equal(status == 0 ? "" : missing + missing, host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rm_RemovesFile()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "data\n");

        var tool = Assert.IsType<Rm>(Rm.TryParse(BuildInvocation("rm", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.False(await FileExistsAsync(fileSystem, "/file.txt"));
    }

    [Fact]
    public async Task Rm_RejectsDirectoryWithoutRecursive()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/dir");

        var tool = Assert.IsType<Rm>(Rm.TryParse(BuildInvocation("rm", "/dir")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.True(await DirectoryExistsAsync(fileSystem, "/dir"));
    }

    [Fact]
    public async Task Rm_RemovesDirectoryRecursively()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/dir");
        fileSystem.AddFile("/dir/file.txt", "data\n");

        var tool = Assert.IsType<Rm>(Rm.TryParse(BuildInvocation("rm", "-r", "/dir")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.False(await DirectoryExistsAsync(fileSystem, "/dir"));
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
}
