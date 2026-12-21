using System;
using Lokad.UnixTools.Tree;

namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class MkdirTestsEndToEnd
{
    [Theory]
    [InlineData("mkdir /missing/../new", 1, false)]
    [InlineData("mkdir /file/../new", 1, false)]
    [InlineData("mkdir -p /file/../new", 1, false)]
    [InlineData("mkdir /new/.", 1, false)]
    [InlineData("mkdir -p /new/.", 0, false)]
    [InlineData("mkdir -p /missing/../new/", 0, true)]
    [InlineData("mkdir /new//", 0, false)]
    public async Task Mkdir_ValidatesTraversalBeforeCreatingTheTarget(string command, int exitCode, bool createsParent)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(command, TreeSource.Source(TreeSource.File("file", "keep")));

        Assert.Equal(exitCode, result.ExitCode);
        Assert.Equal(exitCode == 0, await EndToEndHarness.DirectoryExistsAsync(result.Host, "/new"));
        Assert.Equal(createsParent, await EndToEndHarness.DirectoryExistsAsync(result.Host, "/missing"));
        if (exitCode != 0)
            Assert.Empty(result.Host.FileTree.GetDiff().Changes);
    }

    [Theory]
    [InlineData("mkdir /dir", 1)]
    [InlineData("mkdir -p /dir", 0)]
    [InlineData("mkdir -p /dir/child", 0)]
    [InlineData("mkdir -p /file", 1)]
    [InlineData("mkdir -p /file/child", 1)]
    [InlineData("mkdir /", 1)]
    [InlineData("mkdir -p /", 0)]
    public async Task MkdirParents_AcceptsExistingDirectoriesOnly(string command, int exitCode)
    {
        var tree = TreeSource.Source(TreeSource.Directory("dir"), TreeSource.File("file", "keep"));

        await using var result = await EndToEndHarness.RunScriptAsync(command, tree);

        Assert.Equal(exitCode, result.ExitCode);
        Assert.Equal(exitCode == 0, string.IsNullOrEmpty(result.StdErr));
        Assert.Equal("keep", await EndToEndHarness.ReadFileAsync(result.Host, "/file"));
    }

    [Fact]
    public async Task Mkdir_WithoutPDoesNotCreateMissingParents()
    {
        await using var result = await EndToEndHarness.RunScriptAsync("mkdir /a/b/c", TreeSource.Empty());

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("mkdir: /a/b/c: No such file or directory\n", result.StdErr);
        Assert.False(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/a"));
        Assert.Empty(result.Host.FileTree.GetDiff().Changes);
    }

    [Fact]
    public async Task Mkdir_CreatesDirectory()
    {
        var tree = EndToEndHarness.BuildTree([]);

        await using var result = await EndToEndHarness.RunScriptAsync("mkdir /dir", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.True(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/dir"));
    }

    [Fact]
    public async Task Mkdir_CreatesParentsWithP()
    {
        var tree = EndToEndHarness.BuildTree([]);

        await using var result = await EndToEndHarness.RunScriptAsync("mkdir -p /a/b/c", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.True(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/a"));
        Assert.True(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/a/b"));
        Assert.True(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/a/b/c"));
    }

    [Fact]
    public async Task Mkdir_FailsWhenParentDirectoryIsReadOnly()
    {
        var tree = TreeSource.Source(
            TreeSource.Directory(
                "a",
                DateTimeOffset.UnixEpoch,
                FileTreePermission.ReadOnly));

        await using var result = await EndToEndHarness.RunScriptAsync("mkdir /a/b", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("mkdir: /a/b: Permission denied\n", result.StdErr);
        Assert.False(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/a/b"));
    }

    [Fact]
    public async Task Mkdir_PermissionError_GoesToCommandStdErr()
    {
        var tree = TreeSource.Source(
            TreeSource.Directory(
                "a",
                DateTimeOffset.UnixEpoch,
                FileTreePermission.ReadOnly));

        await using var result = await EndToEndHarness.RunScriptAsync("mkdir /a/b 2> /err", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(string.Empty, result.StdErr);
        Assert.Equal("mkdir: /a/b: Permission denied\n", await EndToEndHarness.ReadFileAsync(result.Host, "/err"));
        Assert.False(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/a/b"));
    }
}
