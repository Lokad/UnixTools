using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed class ArchiveMemberPathTests
{
    [Theory]
    [InlineData("/", "tmp/package", "/tmp/package/file.txt", "tmp/package/file.txt")]
    [InlineData("/tmp/package", "./word", "/tmp/package/word/file.txt", "word/file.txt")]
    [InlineData("/tmp/package", "/tmp/package/word", "/tmp/package/word/file.txt", "tmp/package/word/file.txt")]
    [InlineData("/tmp/package", "../neighbor", "/tmp/neighbor/file.txt", "tmp/neighbor/file.txt")]
    [InlineData("/tmp/package", "../package-other", "/tmp/package-other/file.txt", "tmp/package-other/file.txt")]
    [InlineData("/tmp/package", "..", "/tmp/package/file.txt", "tmp/package/file.txt")]
    public void Creation_UsesOperandBaseThroughoutTraversal(
        string directory, string operand, string entry, string expected)
    {
        var currentDirectory = new ShellPath(directory);
        var root = PathResolution.ResolveArgument(operand, currentDirectory);

        Assert.Equal(expected, ArchiveMemberPath.GetArchiveName(root, new ShellPath(entry), currentDirectory).ToString());
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/tmp/copy")]
    public void ResolvesOnlySafeMembersBelowDestination(string directory)
    {
        var destination = new ShellPath(directory);
        Assert.Null(ArchiveMemberPath.TryResolveMember("../outside.txt", destination));
        Assert.Null(ArchiveMemberPath.TryResolveMember("folder/../../outside.txt", destination));
        Assert.Null(ArchiveMemberPath.TryResolveMember("folder/./file.txt", destination));
        Assert.Null(ArchiveMemberPath.TryResolveMember("folder//file.txt", destination));
        Assert.Null(ArchiveMemberPath.TryResolveMember("/safe/file.txt", destination));
        Assert.Null(ArchiveMemberPath.TryResolveMember("invalid\u0001name", destination));
        Assert.Equal(destination, ArchiveMemberPath.TryResolveMember("", destination));
        Assert.Equal(directory.TrimEnd('/') + "/\\safe\\file.txt", ArchiveMemberPath.TryResolveMember("\\safe\\file.txt", destination)?.Path);
        Assert.Equal(directory.TrimEnd('/') + "/safe/file.txt", ArchiveMemberPath.TryResolveMember("safe/file.txt", destination)?.Path);
        Assert.Equal(directory.TrimEnd('/') + "/safe", ArchiveMemberPath.TryResolveMember("safe/", destination)?.Path);
    }
}
