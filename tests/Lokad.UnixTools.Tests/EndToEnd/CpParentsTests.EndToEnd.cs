using Lokad.UnixTools.Tree;

namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class CpParentsTestsEndToEnd
{
    [Theory]
    [InlineData("/src/dir/a.txt", "/tmp/out/src/dir/a.txt")]
    [InlineData("dir/a.txt", "/tmp/out/dir/a.txt")]
    [InlineData("./dir//a.txt", "/tmp/out/dir/a.txt")]
    [InlineData("dir/../b.txt", "/tmp/out/b.txt")]
    [InlineData("../src/dir/a.txt", "/tmp/src/dir/a.txt")]
    public async Task Parents_PreservesTheSpecifiedSourcePath(string source, string destination)
    {
        var tree = EndToEndHarness.BuildTree(["/tmp/out"], [
            ("/src/dir/a.txt", "script\n"), ("/src/b.txt", "script\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync($"cd /src; cp --parents {source} /tmp/out", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal("script\n", await EndToEndHarness.ReadFileAsync(result.Host, destination));
        Assert.Equal("script\n", await EndToEndHarness.ReadFileAsync(result.Host, "/src/dir/a.txt"));
        Assert.Equal("script\n", await EndToEndHarness.ReadFileAsync(result.Host, "/src/b.txt"));
        Assert.Contains(result.Host.FileTree.GetDiff().Changes, change =>
            change.Path.Path == destination && change.ContentSource.Kind == DiffContentSourceKind.InitialPath);
    }

    [Theory]
    [InlineData("cp --parents one/a.txt 'two words/a.txt' /out")]
    [InlineData("find . -type f -exec cp --parents {} /out \\;")]
    public async Task Parents_CopiesMultipleFilesWithoutFlatteningTheirNames(string command)
    {
        var tree = EndToEndHarness.BuildTree(["/out"], [
            ("/src/one/a.txt", "first"), ("/src/two words/a.txt", "second")]);

        await using var result = await EndToEndHarness.RunScriptAsync("cd /src; " + command, tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal("first", await EndToEndHarness.ReadFileAsync(result.Host, "/out/one/a.txt"));
        Assert.Equal("second", await EndToEndHarness.ReadFileAsync(result.Host, "/out/two words/a.txt"));
    }

    [Theory]
    [InlineData("/missing")]
    [InlineData("/file")]
    public async Task Parents_RequiresAnExistingDestinationDirectory(string destination)
    {
        var tree = EndToEndHarness.BuildTree([("/src/a.txt", "source"), ("/file", "unchanged")]);
        await using var result = await EndToEndHarness.RunScriptAsync($"cp --parents /src/a.txt {destination}", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("cp: target is not a directory\n", result.StdErr);
        Assert.Empty(result.Host.FileTree.GetDiff().Changes);
    }

    [Fact]
    public async Task Parents_ReportsAnIntermediateFileAndContinuesOtherSources()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/src/a.txt", "source"), ("/other/b.txt", "other"), ("/out/src", "unchanged")]);
        await using var result = await EndToEndHarness.RunScriptAsync("cp --parents /src/a.txt /other/b.txt /out", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("cp: /out/src: File exists\n", result.StdErr);
        Assert.Equal("unchanged", await EndToEndHarness.ReadFileAsync(result.Host, "/out/src"));
        Assert.Equal("other", await EndToEndHarness.ReadFileAsync(result.Host, "/out/other/b.txt"));
    }

    [Theory]
    [InlineData("", "new")]
    [InlineData("-n", "old")]
    public async Task Parents_HonorsOverwriteOptions(string options, string expected)
    {
        var tree = EndToEndHarness.BuildTree([("/src/a.txt", "new"), ("/out/src/a.txt", "old")]);
        await using var result = await EndToEndHarness.RunScriptAsync($"cp --parents {options} /src/a.txt /out", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal(expected, await EndToEndHarness.ReadFileAsync(result.Host, "/out/src/a.txt"));
    }

    [Fact]
    public async Task Parents_RejectsAnIntermediateFileDiscardedByNormalization()
    {
        var tree = EndToEndHarness.BuildTree(["/src/dir"], [
            ("/src/a.txt", "new"), ("/out/dir", "blocking file"), ("/out/a.txt", "old")]);

        await using var result = await EndToEndHarness.RunScriptAsync("cd /src; cp --parents dir/../a.txt /out", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("cp: /out/dir/..: File exists\n", result.StdErr);
        Assert.Equal("old", await EndToEndHarness.ReadFileAsync(result.Host, "/out/a.txt"));
        Assert.Empty(result.Host.FileTree.GetDiff().Changes);
    }

    [Fact]
    public async Task Parents_CreatesIntermediateDirectoriesDiscardedByNormalization()
    {
        var tree = EndToEndHarness.BuildTree(["/src/dir", "/out"], [("/src/a.txt", "source")]);

        await using var result = await EndToEndHarness.RunScriptAsync("cd /src; cp --parents dir/../a.txt /out", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal("source", await EndToEndHarness.ReadFileAsync(result.Host, "/out/a.txt"));
        Assert.True(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/out/dir"));
    }

    [Fact]
    public async Task Parents_CopiesADirectoryOperandEndingInParentTraversal()
    {
        var tree = EndToEndHarness.BuildTree(["/src/dir", "/out"], [("/src/file", "copy")]);

        await using var result = await EndToEndHarness.RunScriptAsync("cd /src; cp -r --parents dir/.. /out", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("copy", await EndToEndHarness.ReadFileAsync(result.Host, "/out/file"));
        Assert.True(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/out/dir"));
    }

    [Theory]
    [InlineData("/missing/../out")]
    [InlineData("/file/../out")]
    public async Task Parents_RejectsInvalidDestinationTraversalBeforeCreatingDirectories(string destination)
    {
        var tree = EndToEndHarness.BuildTree(["/out"], [("/src/child", "copy"), ("/file", "keep")]);

        await using var result = await EndToEndHarness.RunScriptAsync($"cp --parents /src/child {destination}", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.Host.FileTree.GetDiff().Changes);
    }

    [Theory]
    [InlineData("a.txt/", "Not a directory")]
    [InlineData("a.txt/.", "Not a directory")]
    [InlineData("a.txt/../a.txt", "Not a directory")]
    [InlineData("a.txt/child/../../a.txt", "Not a directory")]
    [InlineData("missing/../a.txt", "No such file or directory")]
    public async Task Parents_RejectsInvalidSourceTraversalWithoutBlockingACorrectedRetry(string source, string error)
    {
        var tree = EndToEndHarness.BuildTree(["/out"], [("/src/a.txt", "source")]);

        await using var result = await EndToEndHarness.RunScriptAsync($"cd /src; cp --parents {source} /out", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal($"cp: {source}: {error}\n", result.StdErr);
        Assert.Empty(result.Host.FileTree.GetDiff().Changes);

        await using var retry = await EndToEndHarness.RunScriptAsync("cd /src; cp --parents a.txt /out", result.Host);
        Assert.Equal(0, retry.ExitCode);
        Assert.Equal("source", await EndToEndHarness.ReadFileAsync(retry.Host, "/out/a.txt"));
    }

    [Theory]
    [InlineData("/src/dir")]
    [InlineData("/src/dir/")]
    [InlineData("/src/dir/.")]
    public async Task Parents_CopiesDirectoriesRecursively(string source)
    {
        var tree = EndToEndHarness.BuildTree(["/out"], [("/src/dir/a.txt", "source")]);
        await using var result = await EndToEndHarness.RunScriptAsync($"cp -r --parents {source} /out", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal("source", await EndToEndHarness.ReadFileAsync(result.Host, "/out/src/dir/a.txt"));
    }

    [Theory]
    [InlineData("cp --parents /src/dir /out", "omitting directory")]
    [InlineData("cp -r --parents /src /src/out", "cannot copy")]
    [InlineData("cp --parents /src/missing/a.txt /out", "No such file")]
    [InlineData("cd /src/dir; cp --parents ../../src/dir/a.txt /out", "destination")]
    public async Task Parents_RejectsInvalidCopiesBeforeCreatingDirectories(string command, string error)
    {
        var tree = EndToEndHarness.BuildTree(["/out", "/src/out"], [("/src/dir/a.txt", "source")]);
        await using var result = await EndToEndHarness.RunScriptAsync(command, tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains(error, result.StdErr);
        Assert.Empty(result.Host.FileTree.GetDiff().Changes);
    }

    [Fact]
    public async Task Parents_ReportsReadOnlyDestinationThroughRedirectedStderr()
    {
        var tree = TreeSource.Source(
            TreeSource.Directory("out", DateTimeOffset.UnixEpoch, FileTreePermission.ReadOnly),
            TreeSource.Directory("src", TreeSource.File("a.txt", "source", DateTimeOffset.UnixEpoch)));
        await using var result = await EndToEndHarness.RunScriptAsync("cp --parents /src/a.txt /out 2>/errors", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal("cp: /out/src: Permission denied\n", await EndToEndHarness.ReadFileAsync(result.Host, "/errors"));
        Assert.False(await EndToEndHarness.FileExistsAsync(result.Host, "/out/src/a.txt"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Parents_ChecksTheCombinedDestinationPathBeforeCreatingDirectories(bool depthLimit)
    {
        var source = "/" + (depthLimit ? string.Join('/', Enumerable.Repeat("src", 48)) : new string('s', 2000)) + "/a.txt";
        var destination = "/" + (depthLimit ? string.Join('/', Enumerable.Repeat("out", 16)) : new string('d', 2200));
        var tree = EndToEndHarness.BuildTree([destination], [(source, "source")]);

        await using var result = await EndToEndHarness.RunScriptAsync($"cp --parents {source} {destination}", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("path exceeds", result.StdErr);
        Assert.Empty(result.Host.FileTree.GetDiff().Changes);
    }

    [Fact]
    public async Task Parents_BoundsSourceTraversalIncludingTheWorkingDirectory()
    {
        var currentDirectory = "/" + string.Join('/', Enumerable.Repeat("src", 64));
        var tree = EndToEndHarness.BuildTree(["/out"], [(currentDirectory + "/a.txt", "source")]);

        await using var result = await EndToEndHarness.RunScriptAsync($"cd {currentDirectory}; cp --parents a.txt /out", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("path exceeds", result.StdErr);
        Assert.Empty(result.Host.FileTree.GetDiff().Changes);
    }
}
