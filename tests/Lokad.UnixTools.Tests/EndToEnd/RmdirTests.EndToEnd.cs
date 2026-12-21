using System;
using Lokad.UnixTools.Tree;

namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class RmdirTestsEndToEnd
{
    [Theory]
    [InlineData("-p")]
    [InlineData("--parents")]
    [InlineData("-pp --parents")]
    public async Task ParentsStopAtOperandBoundaryInWorkingDirectory(string flags)
    {
        var tree = EndToEndHarness.BuildTree(["/cwd/a/b/c"], []);
        await using var result = await EndToEndHarness.RunScriptAsync($"cd cwd; rmdir {flags} a//b/c/", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.True(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/cwd"));
        Assert.False(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/cwd/a"));
    }

    [Fact]
    public async Task ParentFailureStopsThatBranchAndContinuesNextOperand()
    {
        var tree = EndToEndHarness.BuildTree(["/a/b/leaf", "/a/b/keep", "/other/dir"], []);
        await using var result = await EndToEndHarness.RunScriptAsync("rmdir -p a/b/leaf other/dir", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("rmdir: a/b: Directory not empty\n", result.StdErr);
        Assert.False(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/a/b/leaf"));
        Assert.True(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/a/b/keep"));
        Assert.False(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/other"));
    }

    [Theory]
    [InlineData("rm -d empty/ file")]
    [InlineData("rm --dir -dd empty file")]
    [InlineData("rm -ff --force -d missing empty file")]
    public async Task RemoveDirectoryModeDeletesEmptyDirectoriesAndFiles(string script)
    {
        var tree = TreeSource.Source(TreeSource.Directory("empty"), TreeSource.File("file", "x"));
        await using var result = await EndToEndHarness.RunScriptAsync(script, tree);
        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.False(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/empty"));
        Assert.False(await EndToEndHarness.FileExistsAsync(result.Host, "/file"));
    }

    [Theory]
    [InlineData("-df", 1)]
    [InlineData("--dir --recursive -r", 0)]
    public async Task OnlyRecursiveModeDescendsIntoNonemptyDirectory(string flags, int status)
    {
        var tree = EndToEndHarness.BuildTree([("/dir/file", "x")]);
        await using var result = await EndToEndHarness.RunScriptAsync($"rm {flags} dir", tree);
        Assert.Equal(status, result.ExitCode);
        Assert.Equal(status != 0, await EndToEndHarness.FileExistsAsync(result.Host, "/dir/file"));
        Assert.Equal(status == 0 ? "" : "rm: dir: Directory not empty\n", result.StdErr);
    }

    [Theory]
    [InlineData("rmdir missing/../empty", 1)]
    [InlineData("rmdir file/../empty", 1)]
    [InlineData("rmdir empty/.", 1)]
    [InlineData("rmdir empty/.//", 1)]
    [InlineData("rmdir parent/child/..", 1)]
    [InlineData("rm -r missing/../parent", 1)]
    [InlineData("rm -rf missing/../parent", 0)]
    [InlineData("rm -rf file/../parent", 0)]
    [InlineData("mv parent/. moved", 1)]
    public async Task InvalidTraversalPreservesDirectoriesAndDescendants(string script, int exitCode)
    {
        var tree = TreeSource.Source(TreeSource.Directory("empty"), TreeSource.File("file", "keep"),
            TreeSource.Directory("parent", TreeSource.Directory("child"), TreeSource.File("nested", "keep")));

        await using var result = await EndToEndHarness.RunScriptAsync(script, tree);

        Assert.Equal(exitCode, result.ExitCode);
        Assert.Empty(result.Host.FileTree.GetDiff().Changes);
        Assert.Equal(exitCode == 0, result.StdErr.Length == 0);
    }

    [Theory]
    [InlineData("rmdir other/../empty/", "/empty")]
    [InlineData("rmdir /../empty/", "/empty")]
    [InlineData("rm -r other/../parent/", "/parent")]
    [InlineData("mv other/../parent/ moved", "/parent")]
    public async Task DirectoryRemovalPreservesValidTraversal(string script, string removed)
    {
        var tree = TreeSource.Source(TreeSource.Directory("empty"), TreeSource.Directory("other"),
            TreeSource.Directory("parent", TreeSource.Directory("child")));

        await using var result = await EndToEndHarness.RunScriptAsync(script, tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.False(await EndToEndHarness.DirectoryExistsAsync(result.Host, removed));
        Assert.True(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/other"));
    }

    [Theory]
    [InlineData("rm -r tree/checkpoint/../../tree")]
    [InlineData("rm -rf tree/checkpoint/../../tree")]
    [InlineData("mv tree/checkpoint/../../tree moved")]
    public async Task RecursiveRemovalCanDeleteDirectoriesTraversedByItsOperand(string script)
    {
        var tree = TreeSource.Source(TreeSource.Directory("tree",
            TreeSource.Directory("checkpoint", TreeSource.File("inside", "first")),
            TreeSource.Directory("remaining", TreeSource.File("keep", "second"))));

        await using var result = await EndToEndHarness.RunScriptAsync(script, tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.False(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/tree"));
        if (script.StartsWith("mv", StringComparison.Ordinal))
        {
            Assert.Equal("first", await EndToEndHarness.ReadFileAsync(result.Host, "/moved/checkpoint/inside"));
            Assert.Equal("second", await EndToEndHarness.ReadFileAsync(result.Host, "/moved/remaining/keep"));
        }
    }

    [Theory]
    [InlineData("rmdir ./dir//", "rmdir: ./dir//: Directory not empty\n")]
    [InlineData("find /dir -maxdepth 0 -delete", "find: cannot delete /dir: Directory not empty\n")]
    public async Task DirectoryDeletion_PreservesNonEmptyDirectories(string script, string error)
    {
        var tree = TreeSource.Source(TreeSource.Directory("dir",
            TreeSource.File("file", "keep"), TreeSource.Directory("sub")));

        await using var result = await EndToEndHarness.RunScriptAsync(script, tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(error, result.StdErr);
        Assert.Equal("keep", await EndToEndHarness.ReadFileAsync(result.Host, "/dir/file"));
        Assert.True(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/dir/sub"));
        Assert.Empty(result.Host.FileTree.GetDiff().Changes);
    }

    [Theory]
    [InlineData("rmdir", 1, "rmdir: missing operand\n", true, true)]
    [InlineData("rmdir --", 1, "rmdir: missing operand\n", true, true)]
    [InlineData("rmdir -p empty", 0, "", false, true)]
    [InlineData("rmdir --parents empty", 0, "", false, true)]
    [InlineData("rmdir empty -p", 0, "", false, true)]
    [InlineData("rmdir empty", 0, "", false, true)]
    [InlineData("rmdir missing empty", 1, "rmdir: missing: No such file or directory\n", false, true)]
    [InlineData("rmdir -- -p", 0, "", true, false)]
    public async Task Rmdir_PreservesParserStatusAndOperandHandling(
        string script, int exitCode, string error, bool emptyRemains, bool dashPRemains)
    {
        var tree = EndToEndHarness.BuildTree(["/empty", "/-p"], []);

        await using var result = await EndToEndHarness.RunScriptAsync(script, tree);

        Assert.Equal(exitCode, result.ExitCode);
        Assert.Equal(error, result.StdErr);
        Assert.Equal("", result.StdOut);
        Assert.Equal(emptyRemains, await EndToEndHarness.DirectoryExistsAsync(result.Host, "/empty"));
        Assert.Equal(dashPRemains, await EndToEndHarness.DirectoryExistsAsync(result.Host, "/-p"));
    }

    [Fact]
    public async Task Rmdir_FailsWhenTargetDirectoryIsReadOnly()
    {
        var tree = TreeSource.Source(
            TreeSource.Directory("dir", DateTimeOffset.UnixEpoch, FileTreePermission.ReadOnly));

        await using var result = await EndToEndHarness.RunScriptAsync("rmdir /dir", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("rmdir: /dir: Permission denied\n", result.StdErr);
        Assert.True(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/dir"));
    }

    [Fact]
    public async Task Rmdir_FailsWhenParentDirectoryIsReadOnly()
    {
        var tree = TreeSource.Source(
            TreeSource.Directory(
                "parent",
                DateTimeOffset.UnixEpoch,
                FileTreePermission.ReadOnly,
                TreeSource.Directory("dir", DateTimeOffset.UnixEpoch, FileTreePermission.ReadWrite)));

        await using var result = await EndToEndHarness.RunScriptAsync("rmdir /parent/dir", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("rmdir: /parent/dir: Permission denied\n", result.StdErr);
        Assert.True(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/parent/dir"));
    }

    [Fact]
    public async Task Rmdir_PermissionError_GoesToCommandStdErr()
    {
        var tree = TreeSource.Source(
            TreeSource.Directory("dir", DateTimeOffset.UnixEpoch, FileTreePermission.ReadOnly));

        await using var result = await EndToEndHarness.RunScriptAsync("rmdir /dir 2> /err", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(string.Empty, result.StdErr);
        Assert.Equal("rmdir: /dir: Permission denied\n", await EndToEndHarness.ReadFileAsync(result.Host, "/err"));
        Assert.True(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/dir"));
    }
}
