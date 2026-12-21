using System.Threading;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Tree;

namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class CpTestsEndToEnd
{
    [Theory]
    [InlineData("cp /source.txt /source.txt")]
    [InlineData("cp /dir/child.txt /dir")]
    [InlineData("mv /source.txt /source.txt")]
    [InlineData("mv /dir/child.txt /dir")]
    public async Task CopyOntoItself_FailsWithoutLosingContent(string command)
    {
        var tree = EndToEndHarness.BuildTree([("/source.txt", "original"), ("/dir/child.txt", "keep")]);

        await using var result = await EndToEndHarness.RunScriptAsync(command, tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("same file", result.StdErr);
        Assert.Equal("original", await EndToEndHarness.ReadFileAsync(result.Host, "/source.txt"));
        Assert.Equal("keep", await EndToEndHarness.ReadFileAsync(result.Host, "/dir/child.txt"));
        Assert.Empty(result.Host.FileTree.GetDiff().Changes);
    }

    [Fact]
    public async Task Cp_CopiesFile()
    {
        var tree = EndToEndHarness.BuildTree([("/source.txt", "hello\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("cp /source.txt /dest.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("hello\n", await EndToEndHarness.ReadFileAsync(result.Host, "/dest.txt"));
    }

    [Fact]
    public async Task Cp_CopiesFileIntoDirectory()
    {
        var tree = EndToEndHarness.BuildTree(
            ["/dir"],
            [("/source.txt", "content\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("cp /source.txt /dir", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("content\n", await EndToEndHarness.ReadFileAsync(result.Host, "/dir/source.txt"));
    }

    [Fact]
    public async Task Cp_NoClobberPreservesExistingFile()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/source.txt", "new\n"),
            ("/dest.txt", "old\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("cp -n /source.txt /dest.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("old\n", await EndToEndHarness.ReadFileAsync(result.Host, "/dest.txt"));
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Cp_NoClobberPreservesExistingFilesDuringRecursiveCopy()
    {
        var tree = EndToEndHarness.BuildTree(
            ["/src", "/target", "/target/src"],
            [
                ("/src/existing.txt", "new\n"),
                ("/src/missing.txt", "created\n"),
                ("/target/src/existing.txt", "old\n")
            ]);

        await using var result = await EndToEndHarness.RunScriptAsync("cp -rn /src /target", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("old\n", await EndToEndHarness.ReadFileAsync(result.Host, "/target/src/existing.txt"));
        Assert.Equal("created\n", await EndToEndHarness.ReadFileAsync(result.Host, "/target/src/missing.txt"));
    }

    [Fact]
    public async Task Cp_CopiesDirectoryRecursively()
    {
        var tree = EndToEndHarness.BuildTree(
            ["/src", "/src/sub"],
            [
                ("/src/one.txt", "one\n"),
                ("/src/sub/two.txt", "two\n")
            ]);

        await using var result = await EndToEndHarness.RunScriptAsync("cp -r /src /dest", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("one\n", await EndToEndHarness.ReadFileAsync(result.Host, "/dest/one.txt"));
        Assert.Equal("two\n", await EndToEndHarness.ReadFileAsync(result.Host, "/dest/sub/two.txt"));
    }

    [Fact]
    public async Task Cp_TracksInitialSourceContentInDiff()
    {
        var tree = EndToEndHarness.BuildTree([("/source.txt", "hello\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("cp /source.txt /dest.txt", tree);

        Assert.Equal(0, result.ExitCode);
        var diff = result.Host.FileTree.GetDiff();
        Assert.Contains(diff.Changes, change =>
            change.Kind == TreeChangeKind.FileCreated
            && change.Path.Path == "/dest.txt"
            && change.ContentSource.Kind == DiffContentSourceKind.InitialPath
            && change.ContentSource.InitialPath == "/source.txt");
    }

    [Fact]
    public async Task Cp_TracksNewSourceContentAsInline()
    {
        var tree = EndToEndHarness.BuildTree([]);

        await using var result = await EndToEndHarness.RunScriptAsync("echo hello > /new.txt; cp /new.txt /copy.txt", tree);

        Assert.Equal(0, result.ExitCode);
        var diff = result.Host.FileTree.GetDiff();
        Assert.Contains(diff.Changes, change =>
            change.Kind == TreeChangeKind.FileCreated
            && change.Path.Path == "/copy.txt"
            && change.ContentSource.Kind == DiffContentSourceKind.Inline
            && change.ContentSource.InlineContent.Span.SequenceEqual("hello\n"u8));
    }

    [Fact]
    public async Task Cp_CopiesReadOnlyFile_AndCopyIsReadWrite()
    {
        foreach (var defaultPermission in new[] { FileTreePermission.ReadWrite, FileTreePermission.ReadOnly })
        {
            var host = new BasicShellHost(
                new FileTree(
                    TreeSource.Source(
                        TreeSource.File("source.txt", "hello\n", DateTimeOffset.UnixEpoch, blob: null, permission: FileTreePermission.ReadOnly)),
                    defaultPermission, store: new MemoryStore(), new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes)), StandardShellTools.Registry, ShellCaptureLimits.Standard);

            await using var result = await EndToEndHarness.RunScriptAsync("cp /source.txt /dest.txt", host);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("hello\n", await EndToEndHarness.ReadFileAsync(result.Host, "/dest.txt"));
            var (destFound, permission) = await result.Host.FileTree.TryGetPermissionAsync("/dest.txt", CancellationToken.None);
            Assert.True(destFound);
            Assert.Equal(FileTreePermission.ReadWrite, permission);
        }
    }

    [Fact]
    public async Task Cp_CopiesReadOnlyDirectory_AndCopyTreeIsReadWrite()
    {
        foreach (var defaultPermission in new[] { FileTreePermission.ReadWrite, FileTreePermission.ReadOnly })
        {
            var host = new BasicShellHost(
                new FileTree(
                    TreeSource.Source(
                        TreeSource.Directory(
                            "src",
                            DateTimeOffset.UnixEpoch,
                            FileTreePermission.ReadOnly,
                            TreeSource.File("one.txt", "one\n", DateTimeOffset.UnixEpoch, blob: null, permission: FileTreePermission.ReadOnly))),
                    defaultPermission, store: new MemoryStore(), new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes)), StandardShellTools.Registry, ShellCaptureLimits.Standard);

            await using var result = await EndToEndHarness.RunScriptAsync("cp -r /src /dest", host);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal("one\n", await EndToEndHarness.ReadFileAsync(result.Host, "/dest/one.txt"));
            var (destDirFound, directoryPermission) = await result.Host.FileTree.TryGetPermissionAsync("/dest", CancellationToken.None);
            Assert.True(destDirFound);
            Assert.Equal(FileTreePermission.ReadWrite, directoryPermission);
            var (destFileFound, filePermission) = await result.Host.FileTree.TryGetPermissionAsync("/dest/one.txt", CancellationToken.None);
            Assert.True(destFileFound);
            Assert.Equal(FileTreePermission.ReadWrite, filePermission);
        }
    }

    [Fact]
    public async Task Cp_FailsWhenOverwritingReadOnlyFile_InSingleFileMode()
    {
        var tree = TreeSource.Source(
            TreeSource.Directory(
                "dst",
                DateTimeOffset.UnixEpoch,
                FileTreePermission.ReadWrite,
                TreeSource.File("target.txt", "old\n", DateTimeOffset.UnixEpoch, blob: null, permission: FileTreePermission.ReadOnly)),
            TreeSource.File("source.txt", "new\n", DateTimeOffset.UnixEpoch));

        await using var result = await EndToEndHarness.RunScriptAsync("cp /source.txt /dst/target.txt", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("cp: /dst/target.txt: Permission denied\n", result.StdErr);
        Assert.Equal("old\n", await EndToEndHarness.ReadFileAsync(result.Host, "/dst/target.txt"));
    }

    [Fact]
    public async Task Cp_FailsWhenCreatingFileInReadOnlyFolder_InSingleFileMode()
    {
        var tree = TreeSource.Source(
            TreeSource.Directory("dst", DateTimeOffset.UnixEpoch, FileTreePermission.ReadOnly),
            TreeSource.File("source.txt", "new\n", DateTimeOffset.UnixEpoch));

        await using var result = await EndToEndHarness.RunScriptAsync("cp /source.txt /dst/target.txt", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("cp: /dst/target.txt: Permission denied\n", result.StdErr);
        Assert.False(await EndToEndHarness.FileExistsAsync(result.Host, "/dst/target.txt"));
    }

    [Fact]
    public async Task Cp_FailsWhenOverwritingReadOnlyFile_InMultiFileMode()
    {
        var tree = TreeSource.Source(
            TreeSource.Directory(
                "dst",
                DateTimeOffset.UnixEpoch,
                FileTreePermission.ReadWrite,
                TreeSource.File("one.txt", "old-one\n", DateTimeOffset.UnixEpoch, blob: null, permission: FileTreePermission.ReadOnly)),
            TreeSource.Directory(
                "src",
                DateTimeOffset.UnixEpoch,
                TreeSource.File("one.txt", "new-one\n", DateTimeOffset.UnixEpoch),
                TreeSource.File("two.txt", "new-two\n", DateTimeOffset.UnixEpoch)));

        await using var result = await EndToEndHarness.RunScriptAsync("cp /src/one.txt /src/two.txt /dst", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("cp: /dst/one.txt: Permission denied\n", result.StdErr);
        Assert.Equal("old-one\n", await EndToEndHarness.ReadFileAsync(result.Host, "/dst/one.txt"));
        Assert.Equal("new-two\n", await EndToEndHarness.ReadFileAsync(result.Host, "/dst/two.txt"));
    }

    [Fact]
    public async Task Cp_FailsWhenCreatingFilesInReadOnlyFolder_InMultiFileMode()
    {
        var tree = TreeSource.Source(
            TreeSource.Directory("dst", DateTimeOffset.UnixEpoch, FileTreePermission.ReadOnly),
            TreeSource.Directory(
                "src",
                DateTimeOffset.UnixEpoch,
                TreeSource.File("one.txt", "new-one\n", DateTimeOffset.UnixEpoch),
                TreeSource.File("two.txt", "new-two\n", DateTimeOffset.UnixEpoch)));

        await using var result = await EndToEndHarness.RunScriptAsync("cp /src/one.txt /src/two.txt /dst", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(
            "cp: /dst/one.txt: Permission denied\n" +
            "cp: /dst/two.txt: Permission denied\n",
            result.StdErr);
        Assert.False(await EndToEndHarness.FileExistsAsync(result.Host, "/dst/one.txt"));
        Assert.False(await EndToEndHarness.FileExistsAsync(result.Host, "/dst/two.txt"));
    }

    [Fact]
    public async Task Cp_PermissionError_GoesToCommandStdErr()
    {
        var tree = TreeSource.Source(
            TreeSource.Directory(
                "dst",
                DateTimeOffset.UnixEpoch,
                FileTreePermission.ReadWrite,
                TreeSource.File("target.txt", "old\n", DateTimeOffset.UnixEpoch, blob: null, permission: FileTreePermission.ReadOnly)),
            TreeSource.File("source.txt", "new\n", DateTimeOffset.UnixEpoch));

        await using var result = await EndToEndHarness.RunScriptAsync("cp /source.txt /dst/target.txt 2> /err", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(string.Empty, result.StdErr);
        Assert.Equal("cp: /dst/target.txt: Permission denied\n", await EndToEndHarness.ReadFileAsync(result.Host, "/err"));
        Assert.Equal("old\n", await EndToEndHarness.ReadFileAsync(result.Host, "/dst/target.txt"));
    }
}
