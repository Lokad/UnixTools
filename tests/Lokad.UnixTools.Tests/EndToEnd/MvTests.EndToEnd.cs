namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class MvTestsEndToEnd
{
    [Theory]
    [InlineData("printf edited > /parent/src/a/b/file", "file", "edited")]
    [InlineData("rm /parent/src/a/b/file; printf new > /parent/src/a/b/new", "new", "new")]
    [InlineData("exec 3> /parent/src/a/b/file; printf buffered >&3", "file", "buffered")]
    public async Task Mv_FailurePreservesEffectiveSourceContentsIncludingInDiffReplay(string prepare, string name, string content)
    {
        var source = TreeSource.Source(TreeSource.Directory("parent", FileTreePermission.ReadOnly,
            TreeSource.Directory("src", TreeSource.Directory("a", TreeSource.Directory("b",
                TreeSource.File("file", "original"))))));
        // Renaming /parent/src is rejected at its readonly parent before any children move.
        await using var result = await EndToEndHarness.RunScriptAsync(prepare + "; mv /parent/src /dest", source);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("mv: /parent/src: Permission denied\n", result.StdErr);
        await AssertUnchangedAsync(result.Host);
        var replay = new BasicShellHost(source, StandardShellTools.Registry,
            new Lokad.ContentAddr.Memory.MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        await replay.FileTree.ApplyDiffsAsync(result.Host.FileTree.GetDiff().Changes, CancellationToken.None);
        await AssertUnchangedAsync(replay);

        async Task AssertUnchangedAsync(BasicShellHost host)
        {
            Assert.Equal(content, await EndToEndHarness.ReadFileAsync(host, "/parent/src/a/b/" + name));
            if (name == "new")
                Assert.False(await EndToEndHarness.FileExistsAsync(host, "/parent/src/a/b/file"));
            Assert.False(await EndToEndHarness.DirectoryExistsAsync(host, "/dest"));
        }
    }

    [Theory]
    [InlineData("mkdir -p src/nested; exec 3>src/nested/out; printf one >&3; mv src moved; printf two >&3; exec 3>&-; cat moved/nested/out; test ! -d src", "onetwo")]
    [InlineData("mkdir -p src/nested dest/src; printf data >src/nested/file; mv src dest; cat dest/src/nested/file; test ! -d src", "data")]
    [InlineData("mkdir -p src dest/src; printf a >src/a; printf b >dest/src/b; mv src dest 2>/dev/null; printf '%s\\n' \"$?\"; cat src/a dest/src/b", "1\nab")]
    public async Task Mv_DirectoryRenamesPreserveFilesAndOpenWriters(string script, string expected)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([]));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Mv_ExistingNonemptyTargetDoesNotPreventLaterOperands(bool noClobber, bool overlappingName)
    {
        var existing = overlappingName ? "/dest/src/file" : "/dest/src/other";
        var tree = EndToEndHarness.BuildTree([
            ("/src/file", "source"), (existing, "keep"), ("/later", "later")]);

        await using var result = await EndToEndHarness.RunScriptAsync($"mv {(noClobber ? "-n" : "--")} /src /later /dest", tree);

        Assert.Equal(noClobber ? 0 : 1, result.ExitCode);
        Assert.Equal(noClobber ? "" : "mv: /dest/src: Directory not empty\n", result.StdErr);
        Assert.Equal("source", await EndToEndHarness.ReadFileAsync(result.Host, "/src/file"));
        Assert.Equal("keep", await EndToEndHarness.ReadFileAsync(result.Host, existing));
        Assert.Equal("later", await EndToEndHarness.ReadFileAsync(result.Host, "/dest/later"));
        Assert.False(await EndToEndHarness.FileExistsAsync(result.Host, "/later"));
    }

    [Fact]
    public async Task Mv_FailedEmptyDirectoryMoveLeavesDestinationMissing()
    {
        var tree = TreeSource.Source(TreeSource.Directory("src", DateTimeOffset.UnixEpoch, FileTreePermission.ReadOnly));

        await using var result = await EndToEndHarness.RunScriptAsync("mv /src /dest", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("mv: /src: Permission denied\n", result.StdErr);
        Assert.True(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/src"));
        Assert.False(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/dest"));
    }

    [Fact]
    public async Task Mv_MovesFile()
    {
        var tree = EndToEndHarness.BuildTree([("/source.txt", "hello\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("mv /source.txt /dest.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.False(await EndToEndHarness.FileExistsAsync(result.Host, "/source.txt"));
        Assert.Equal("hello\n", await EndToEndHarness.ReadFileAsync(result.Host, "/dest.txt"));
    }

    [Fact]
    public async Task Mv_MovesDirectoryIntoDestination()
    {
        var tree = EndToEndHarness.BuildTree(
            ["/src", "/dest"],
            [("/src/one.txt", "one\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("mv /src /dest", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.False(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/src"));
        Assert.Equal("one\n", await EndToEndHarness.ReadFileAsync(result.Host, "/dest/src/one.txt"));
        Assert.Contains(result.Host.FileTree.GetDiff().Changes, change =>
            change.Path.Path == "/dest/src/one.txt"
            && change.ContentSource.Kind == DiffContentSourceKind.InitialPath
            && change.ContentSource.InitialPath == "/src/one.txt");
    }

    [Fact]
    public async Task Mv_TracksInitialSourceContentInDiff()
    {
        var tree = EndToEndHarness.BuildTree([("/source.txt", "hello\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("mv /source.txt /dest.txt", tree);

        Assert.Equal(0, result.ExitCode);
        var diff = result.Host.FileTree.GetDiff();
        Assert.Contains(diff.Changes, change =>
            change.Kind == TreeChangeKind.FileDeleted
            && change.Path.Path == "/source.txt");
        Assert.Contains(diff.Changes, change =>
            change.Kind == TreeChangeKind.FileCreated
            && change.Path.Path == "/dest.txt"
            && change.ContentSource.Kind == DiffContentSourceKind.InitialPath
            && change.ContentSource.InitialPath == "/source.txt");
    }

    [Fact]
    public async Task Mv_TracksNewSourceContentAsInline()
    {
        var tree = EndToEndHarness.BuildTree([]);

        await using var result = await EndToEndHarness.RunScriptAsync("echo hello > /new.txt; mv /new.txt /moved.txt", tree);

        Assert.Equal(0, result.ExitCode);
        var diff = result.Host.FileTree.GetDiff();
        Assert.Contains(diff.Changes, change =>
            change.Kind == TreeChangeKind.FileCreated
            && change.Path.Path == "/moved.txt"
            && change.ContentSource.Kind == DiffContentSourceKind.Inline
            && change.ContentSource.InlineContent.Span.SequenceEqual("hello\n"u8));
    }

    [Fact]
    public async Task Mv_FailsWhenSourceFileIsReadOnly()
    {
        var tree = TreeSource.Source(
            TreeSource.File("source.txt", "hello\n", DateTimeOffset.UnixEpoch, blob: null, permission: FileTreePermission.ReadOnly));

        await using var result = await EndToEndHarness.RunScriptAsync("mv /source.txt /dest.txt", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("mv: /source.txt: Permission denied\n", result.StdErr);
        Assert.True(await EndToEndHarness.FileExistsAsync(result.Host, "/source.txt"));
        Assert.False(await EndToEndHarness.FileExistsAsync(result.Host, "/dest.txt"));
    }

    [Fact]
    public async Task Mv_PreservesPathsWhenSourceDirectoryIsReadOnly()
    {
        var tree = TreeSource.Source(
            TreeSource.Directory(
                "src",
                DateTimeOffset.UnixEpoch,
                FileTreePermission.ReadOnly,
                TreeSource.File("one.txt", "one\n", DateTimeOffset.UnixEpoch)));

        await using var result = await EndToEndHarness.RunScriptAsync("mv /src /dest", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("mv: /src: Permission denied\n", result.StdErr);
        Assert.True(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/src"));
        Assert.Equal("one\n", await EndToEndHarness.ReadFileAsync(result.Host, "/src/one.txt"));
        Assert.False(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/dest"));
    }

    [Fact]
    public async Task Mv_MovesReadOnlyChildrenWithoutChangingTheirPermissions()
    {
        var tree = TreeSource.Source(TreeSource.Directory("src",
            TreeSource.File("a-first.txt", "first\n", DateTimeOffset.UnixEpoch),
            TreeSource.File("z-remaining.txt", "remaining\n", DateTimeOffset.UnixEpoch,
                blob: null, permission: FileTreePermission.ReadOnly)));

        await using var result = await EndToEndHarness.RunScriptAsync("mv /src /dest", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal("first\n", await EndToEndHarness.ReadFileAsync(result.Host, "/dest/a-first.txt"));
        Assert.Equal("remaining\n", await EndToEndHarness.ReadFileAsync(result.Host, "/dest/z-remaining.txt"));
        Assert.False(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/src"));
        Assert.Equal(1, (await result.Host.RunAsync("test -w /dest/z-remaining.txt", CancellationToken.None)).ExitCode);
    }

    [Fact]
    public async Task Mv_FailsWhenSourceParentDirectoryIsReadOnly()
    {
        var tree = TreeSource.Source(
            TreeSource.Directory(
                "src",
                DateTimeOffset.UnixEpoch,
                FileTreePermission.ReadOnly,
                TreeSource.File("file.txt", "hello\n", DateTimeOffset.UnixEpoch, blob: null, permission: FileTreePermission.ReadWrite)));

        await using var result = await EndToEndHarness.RunScriptAsync("mv /src/file.txt /dest.txt", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("mv: /src/file.txt: Permission denied\n", result.StdErr);
        Assert.True(await EndToEndHarness.FileExistsAsync(result.Host, "/src/file.txt"));
        Assert.False(await EndToEndHarness.FileExistsAsync(result.Host, "/dest.txt"));
    }

    [Fact]
    public async Task Mv_FailsWhenOverwritingReadOnlyFile_InSingleFileMode()
    {
        var tree = TreeSource.Source(
            TreeSource.Directory(
                "dst",
                DateTimeOffset.UnixEpoch,
                FileTreePermission.ReadWrite,
                TreeSource.File("target.txt", "old\n", DateTimeOffset.UnixEpoch, blob: null, permission: FileTreePermission.ReadOnly)),
            TreeSource.File("source.txt", "new\n", DateTimeOffset.UnixEpoch));

        await using var result = await EndToEndHarness.RunScriptAsync("mv /source.txt /dst/target.txt", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("mv: /dst/target.txt: Permission denied\n", result.StdErr);
        Assert.True(await EndToEndHarness.FileExistsAsync(result.Host, "/source.txt"));
        Assert.Equal("old\n", await EndToEndHarness.ReadFileAsync(result.Host, "/dst/target.txt"));
    }

    [Fact]
    public async Task Mv_FailsWhenCreatingFileInReadOnlyFolder_InSingleFileMode()
    {
        var tree = TreeSource.Source(
            TreeSource.Directory("dst", DateTimeOffset.UnixEpoch, FileTreePermission.ReadOnly),
            TreeSource.File("source.txt", "new\n", DateTimeOffset.UnixEpoch));

        await using var result = await EndToEndHarness.RunScriptAsync("mv /source.txt /dst/target.txt", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("mv: /dst/target.txt: Permission denied\n", result.StdErr);
        Assert.True(await EndToEndHarness.FileExistsAsync(result.Host, "/source.txt"));
        Assert.False(await EndToEndHarness.FileExistsAsync(result.Host, "/dst/target.txt"));
    }

    [Fact]
    public async Task Mv_FailsWhenDestinationParentDirectoryDoesNotExist()
    {
        var tree = EndToEndHarness.BuildTree([("/x", "new\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("mv /x /a/b", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("mv: /a/b: No such file or directory\n", result.StdErr);
        Assert.True(await EndToEndHarness.FileExistsAsync(result.Host, "/x"));
        Assert.False(await EndToEndHarness.FileExistsAsync(result.Host, "/a/b"));
    }

    [Fact]
    public async Task Mv_FailsWhenOverwritingReadOnlyFile_InMultiFileMode()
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

        await using var result = await EndToEndHarness.RunScriptAsync("mv /src/one.txt /src/two.txt /dst", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("mv: /dst/one.txt: Permission denied\n", result.StdErr);
        Assert.True(await EndToEndHarness.FileExistsAsync(result.Host, "/src/one.txt"));
        Assert.Equal("old-one\n", await EndToEndHarness.ReadFileAsync(result.Host, "/dst/one.txt"));
        Assert.Equal("new-two\n", await EndToEndHarness.ReadFileAsync(result.Host, "/dst/two.txt"));
        Assert.False(await EndToEndHarness.FileExistsAsync(result.Host, "/src/two.txt"));
    }

    [Fact]
    public async Task Mv_NFlag_DoesNotOverwriteExistingFile()
    {
        var tree = EndToEndHarness.BuildTree([("/source.txt", "new\n"), ("/dest.txt", "old\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("mv -n /source.txt /dest.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.True(await EndToEndHarness.FileExistsAsync(result.Host, "/source.txt"));
        Assert.Equal("old\n", await EndToEndHarness.ReadFileAsync(result.Host, "/dest.txt"));
    }

    [Fact]
    public async Task Mv_FailsWhenCreatingFilesInReadOnlyFolder_InMultiFileMode()
    {
        var tree = TreeSource.Source(
            TreeSource.Directory("dst", DateTimeOffset.UnixEpoch, FileTreePermission.ReadOnly),
            TreeSource.Directory(
                "src",
                DateTimeOffset.UnixEpoch,
                TreeSource.File("one.txt", "new-one\n", DateTimeOffset.UnixEpoch),
                TreeSource.File("two.txt", "new-two\n", DateTimeOffset.UnixEpoch)));

        await using var result = await EndToEndHarness.RunScriptAsync("mv /src/one.txt /src/two.txt /dst", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(
            "mv: /dst/one.txt: Permission denied\n" +
            "mv: /dst/two.txt: Permission denied\n",
            result.StdErr);
        Assert.True(await EndToEndHarness.FileExistsAsync(result.Host, "/src/one.txt"));
        Assert.True(await EndToEndHarness.FileExistsAsync(result.Host, "/src/two.txt"));
    }
}
