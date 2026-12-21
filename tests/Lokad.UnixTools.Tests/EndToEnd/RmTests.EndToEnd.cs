using System;
using Lokad.UnixTools.Tree;

namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class RmTestsEndToEnd
{
    [Theory]
    [InlineData("-r", "dir/.", ".", "later")]
    [InlineData("-rf", "dir/.", ".", "later")]
    [InlineData("-Rf", "dir/sub/..", ".", "later")]
    [InlineData("-rf", "dir/.///", ".", "later")]
    [InlineData("-rf", "dir/sub/..//", ".", "later")]
    [InlineData("-r", ".", "dir", "../later")]
    [InlineData("-rf", "..", "dir/sub", "../../later")]
    [InlineData("-rf", ".", "dir", "../later")]
    public async Task RmRecursive_RejectsTerminalDotsBeforeTraversalAndContinuesOperands(
        string options, string path, string workingDirectory, string later)
    {
        var tree = EndToEndHarness.BuildTree(
            [("/work/dir/file", "keep\n"), ("/work/dir/sub/file", "nested\n"), ("/work/later", "remove\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync($"cd /work/{workingDirectory}; rm {options} {path} {later}", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal($"rm: {path}: refusing to remove '.' or '..' directory\n", result.StdErr);
        Assert.Equal("", result.StdOut);
        Assert.Equal("keep\n", await EndToEndHarness.ReadFileAsync(result.Host, "/work/dir/file"));
        Assert.Equal("nested\n", await EndToEndHarness.ReadFileAsync(result.Host, "/work/dir/sub/file"));
        Assert.False(await EndToEndHarness.FileExistsAsync(result.Host, "/work/later"));
    }

    [Theory]
    [InlineData("dir/./sub", "dir/sub")]
    [InlineData("dir/sub/../sub", "dir/sub")]
    [InlineData("dir/.../", "dir/...")]
    [InlineData("dir/.hidden", "dir/.hidden")]
    [InlineData("dir/name..", "dir/name..")]
    public async Task RmRecursive_PreservesOrdinaryDotPathSemantics(string path, string target)
    {
        var tree = EndToEndHarness.BuildTree(
            [("/work/dir/file", "keep\n"), ($"/work/{target}/file", "remove\n"), ("/work/later", "remove\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync($"cd /work; rm -rf {path} later", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("", result.StdErr);
        Assert.Equal("keep\n", await EndToEndHarness.ReadFileAsync(result.Host, "/work/dir/file"));
        Assert.False(await EndToEndHarness.DirectoryExistsAsync(result.Host, $"/work/{target}"));
        Assert.False(await EndToEndHarness.FileExistsAsync(result.Host, "/work/later"));
    }

    [Theory]
    [InlineData("-r", "/")]
    [InlineData("-rf", "/")]
    [InlineData("-Rf", "//")]
    [InlineData("-rf", "/dir/..")]
    public async Task RmRecursive_RejectsRootBeforeTraversalAndContinuesOperands(string options, string root)
    {
        var tree = EndToEndHarness.BuildTree(
            [("/keep", "keep"), ("/dir/file", "nested"), ("/later", "remove")]);

        await using var result = await EndToEndHarness.RunScriptAsync($"rm {options} {root} /later", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal($"rm: {root}: refusing to remove root directory\n", result.StdErr);
        Assert.Equal("", result.StdOut);
        Assert.Equal("keep", await EndToEndHarness.ReadFileAsync(result.Host, "/keep"));
        Assert.Equal("nested", await EndToEndHarness.ReadFileAsync(result.Host, "/dir/file"));
        Assert.False(await EndToEndHarness.FileExistsAsync(result.Host, "/later"));
    }

    [Theory]
    [InlineData("rm", 1, "rm: missing operand\n")]
    [InlineData("rm --", 1, "rm: missing operand\n")]
    [InlineData("rm -f", 0, "")]
    [InlineData("rm -rf", 0, "")]
    [InlineData("rm -f --", 0, "")]
    public async Task Rm_ForceAllowsMissingOperands(string script, int expectedStatus, string expectedError)
    {
        var tree = EndToEndHarness.BuildTree([("/keep", "keep")]);

        await using var result = await EndToEndHarness.RunScriptAsync(script, tree);

        Assert.Equal(expectedStatus, result.ExitCode);
        Assert.Equal(expectedError, result.StdErr);
        Assert.Equal("", result.StdOut);
        Assert.Empty(result.Host.FileTree.GetDiff().Changes);
    }

    [Fact]
    public async Task Rm_ForceContinuesAfterANonrecursiveDirectoryError()
    {
        var tree = EndToEndHarness.BuildTree(["/dir"], [("/good", "remove")]);

        await using var result = await EndToEndHarness.RunScriptAsync("rm -f dir good", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("rm: dir: Is a directory\n", result.StdErr);
        Assert.True(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/dir"));
        Assert.False(await EndToEndHarness.FileExistsAsync(result.Host, "/good"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RmRecursive_PreservesFailedChildrenButContinuesSiblings(bool force)
    {
        var tree = TreeSource.Source(TreeSource.Directory("dir", FileTreePermission.ReadWrite,
            TreeSource.Directory("a-locked", FileTreePermission.ReadOnly, TreeSource.File("file", "keep")),
            TreeSource.File("z-good", "remove")));

        await using var result = await EndToEndHarness.RunScriptAsync(force ? "rm -rf dir" : "rm -r dir", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("rm: dir/a-locked/file: Permission denied\n", result.StdErr);
        Assert.Equal("keep", await EndToEndHarness.ReadFileAsync(result.Host, "/dir/a-locked/file"));
        Assert.False(await EndToEndHarness.FileExistsAsync(result.Host, "/dir/z-good"));
        Assert.True(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/dir"));
    }

    [Fact]
    public async Task Rm_RemovesFile()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "data\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("rm /file.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.False(await EndToEndHarness.FileExistsAsync(result.Host, "/file.txt"));
    }

    [Fact]
    public async Task Rm_RejectsDirectoryWithoutRecursive()
    {
        var tree = EndToEndHarness.BuildTree(["/dir"], []);

        await using var result = await EndToEndHarness.RunScriptAsync("rm /dir", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.True(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/dir"));
    }

    [Fact]
    public async Task Rm_RemovesDirectoryRecursively()
    {
        var tree = EndToEndHarness.BuildTree(
            ["/dir"],
            [("/dir/file.txt", "data\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("rm -r /dir", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.False(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/dir"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("-f")]
    public async Task Rm_FailsWhenTargetFileIsReadOnly(string flags)
    {
        var tree = TreeSource.Source(
            TreeSource.File("file.txt", "data\n", DateTimeOffset.UnixEpoch, blob: null, permission: FileTreePermission.ReadOnly));

        await using var result = await EndToEndHarness.RunScriptAsync($"rm {flags} /file.txt", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("rm: /file.txt: Permission denied\n", result.StdErr);
        Assert.True(await EndToEndHarness.FileExistsAsync(result.Host, "/file.txt"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("-f")]
    public async Task Rm_FailsWhenParentDirectoryIsReadOnly(string flags)
    {
        var tree = TreeSource.Source(
            TreeSource.Directory(
                "dir",
                DateTimeOffset.UnixEpoch,
                FileTreePermission.ReadOnly,
                TreeSource.File("file.txt", "data\n", DateTimeOffset.UnixEpoch, blob: null, permission: FileTreePermission.ReadWrite)));

        await using var result = await EndToEndHarness.RunScriptAsync($"rm {flags} /dir/file.txt", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("rm: /dir/file.txt: Permission denied\n", result.StdErr);
        Assert.True(await EndToEndHarness.FileExistsAsync(result.Host, "/dir/file.txt"));
    }

    [Theory]
    [InlineData("-r")]
    [InlineData("-rf")]
    public async Task RmRecursive_FailsWhenReadOnlyDescendantWouldBeDeleted(string flags)
    {
        var tree = TreeSource.Source(
            TreeSource.Directory(
                "dir",
                DateTimeOffset.UnixEpoch,
                FileTreePermission.ReadWrite,
                TreeSource.File("a.txt", "a\n", DateTimeOffset.UnixEpoch, blob: null, permission: FileTreePermission.ReadWrite),
                TreeSource.File("b.txt", "b\n", DateTimeOffset.UnixEpoch, blob: null, permission: FileTreePermission.ReadOnly)));

        await using var result = await EndToEndHarness.RunScriptAsync($"rm {flags} /dir", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("rm: /dir/b.txt: Permission denied\n", result.StdErr);
        Assert.True(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/dir"));
    }

    [Theory]
    [InlineData("-r")]
    [InlineData("-rf")]
    public async Task RmRecursive_FailsWhenParentDirectoryIsReadOnly(string flags)
    {
        var tree = TreeSource.Source(
            TreeSource.Directory(
                "parent",
                DateTimeOffset.UnixEpoch,
                FileTreePermission.ReadOnly,
                TreeSource.Directory(
                    "dir",
                    DateTimeOffset.UnixEpoch,
                    FileTreePermission.ReadWrite,
                    TreeSource.File("a.txt", "a\n", DateTimeOffset.UnixEpoch))));

        await using var result = await EndToEndHarness.RunScriptAsync($"rm {flags} /parent/dir", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("rm: /parent/dir: Permission denied\n", result.StdErr);
        Assert.True(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/parent/dir"));
    }

    [Fact]
    public async Task Rm_PermissionError_GoesToCommandStdErr()
    {
        var tree = TreeSource.Source(
            TreeSource.File("file.txt", "data\n", DateTimeOffset.UnixEpoch, blob: null, permission: FileTreePermission.ReadOnly));

        await using var result = await EndToEndHarness.RunScriptAsync("rm /file.txt 2> /err", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(string.Empty, result.StdErr);
        Assert.Equal("rm: /file.txt: Permission denied\n", await EndToEndHarness.ReadFileAsync(result.Host, "/err"));
        Assert.True(await EndToEndHarness.FileExistsAsync(result.Host, "/file.txt"));
    }

    [Theory]
    [InlineData("rm /missing", 1)]
    [InlineData("rm -f /missing", 0)]
    [InlineData("rm -rf /missing/child", 0)]
    [InlineData("rm -f /dir", 1)]
    [InlineData("rm -f /file/child", 0)]
    [InlineData("rm -f /file/missing/child", 0)]
    [InlineData("rm -rf /file/missing/child", 0)]
    public async Task RmForce_IgnoresMissingAndBlockedPaths(string command, int exitCode)
    {
        var tree = TreeSource.Source(TreeSource.Directory("dir"), TreeSource.File("file", "keep"));

        await using var result = await EndToEndHarness.RunScriptAsync(command, tree);

        Assert.Equal(exitCode, result.ExitCode);
        Assert.Equal(exitCode == 0, string.IsNullOrEmpty(result.StdErr));
        Assert.Equal("keep", await EndToEndHarness.ReadFileAsync(result.Host, "/file"));
        Assert.True(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/dir"));
    }

    [Fact]
    public async Task RmForce_ContinuesAfterDeniedDeletionAndRetainsFailureStatus()
    {
        var tree = TreeSource.Source(
            TreeSource.File("locked", "keep", DateTimeOffset.UnixEpoch, null, FileTreePermission.ReadOnly),
            TreeSource.File("next", "remove"));

        await using var result = await EndToEndHarness.RunScriptAsync("rm -f /locked /missing /next", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("rm: /locked: Permission denied\n", result.StdErr);
        Assert.True(await EndToEndHarness.FileExistsAsync(result.Host, "/locked"));
        Assert.False(await EndToEndHarness.FileExistsAsync(result.Host, "/next"));
    }
}
