namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class ArchiveCreationTestsEndToEnd
{
    [Fact]
    public async Task Zip_StdinListFeedsStdoutArchiveWithContents()
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "printf 'file\\n' | zip -@ - | unzip -p -", EndToEndHarness.BuildTree([("/file", "payload")]));

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal("payload", result.StdOut);
    }

    [Theory]
    [InlineData("find . -type f -iname '*.pdf' | zip /tmp/presentations.zip -@")]
    [InlineData("zip /tmp/presentations.zip -@ < /list")]
    [InlineData("zip -qj@ --compression-level=0 /tmp/presentations.zip < /list")]
    public async Task Zip_ArchivesPipedAndRedirectedFilenameLists(string command)
    {
        var tree = EndToEndHarness.BuildTree(["/tmp"],
            [("/input/first deck.pdf", "first"), ("/input/second.PDF", "second"),
             ("/input/ignore.txt", "ignore"), ("/list", "first deck.pdf\n./second.PDF")]);

        await using var result = await EndToEndHarness.RunScriptAsync(
            $"cd /input && {command} && unzip -Z1 /tmp/presentations.zip", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Contains("first deck.pdf\n", result.StdOut);
        Assert.Contains("second.PDF\n", result.StdOut);
        Assert.Equal(2, result.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
    }

    [Theory]
    [InlineData("tar -cf", "tar -tf", "/dir /dir/../dir", "dir/input")]
    [InlineData("tar -cf", "tar -tf", "/dir/../dir /dir", "dir/input")]
    [InlineData("zip -r", "unzip -Z1", "/dir /dir/../dir", "dir/input")]
    [InlineData("zip -r", "unzip -Z1", "/dir/../dir /dir", "dir/input")]
    [InlineData("tar -cf", "tar -tf", "/dir/input /dir/../dir/input", "dir/input")]
    [InlineData("zip", "unzip -Z1", "/dir/input /dir/../dir/input", "dir/input")]
    [InlineData("tar -cf", "tar -tf", "/dir/input /dir/../dir", "dir/input")]
    [InlineData("zip -r", "unzip -Z1", "/dir/input /dir/../dir", "dir/input")]
    [InlineData("zip -j", "unzip -Z1", "/dir/input /dir/../dir/input", "input")]
    [InlineData("zip -rj", "unzip -Z1", "/dir /dir/../dir", "input")]
    public async Task Creation_StoresEquivalentInputsWithFormatSpecificMultiplicity(string create, string list, string operands, string expectedName)
    {
        var tree = EndToEndHarness.BuildTree([("/dir/input", "payload")]);

        await using var result = await EndToEndHarness.RunScriptAsync($"{create} /archive {operands} && {list} /archive", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        var names = result.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(create == "tar -cf" ? 2 : 1, names.Count(name => name == expectedName));
        if (create != "tar -cf")
            Assert.Equal(names.Length, names.Distinct().Count());
    }

    [Theory]
    [InlineData("tar -cf /archive /dir /missing/../dir")]
    [InlineData("zip -r /archive /dir /missing/../dir")]
    [InlineData("tar -cf /archive /dir /dir/input/..")]
    [InlineData("zip -r /archive /dir /dir/input/..")]
    [InlineData("tar -cf /archive /dir /dir/input/")]
    [InlineData("zip -r /archive /dir /dir/input/")]
    [InlineData("tar -cf /archive /dir/input /dir/input/.")]
    [InlineData("zip -r /archive /dir/input /dir/input/.")]
    [InlineData("tar -cf /archive /dir/../dir/input /dir//../dir/input/.")]
    [InlineData("zip -r /archive /dir/../dir/input /dir//../dir/input/.")]
    [InlineData("tar -cf /archive /dir/../dir/input /dir//../dir/input/")]
    [InlineData("zip -r /archive /dir/../dir/input /dir//../dir/input/")]
    [InlineData("tar -cf /archive -T /paths")]
    public async Task Creation_OverlappingRootsDoNotHideTraversalFailures(string script)
    {
        var tree = EndToEndHarness.BuildTree([
            ("/dir/input", "payload"), ("/paths", "/dir\n/missing/../dir\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync(script, tree);

        Assert.Equal(script.StartsWith("tar ", StringComparison.Ordinal) ? 2 : 1, result.ExitCode);
        Assert.NotEmpty(result.StdErr);
    }

    [Theory]
    [InlineData("zip /archive", "a.txt /a.txt")]
    [InlineData("zip /archive", "/a.txt a.txt")]
    [InlineData("tar -cf /archive", "a.txt /a.txt")]
    [InlineData("tar -cf /archive", "/a.txt a.txt")]
    [InlineData("zip -r /archive", "d /d")]
    [InlineData("zip -r /archive", "/d d")]
    [InlineData("tar -cf /archive", "d /d")]
    [InlineData("tar -cf /archive", "/d d")]
    [InlineData("zip /archive", "d/child /d")]
    [InlineData("zip /archive", "/d d/child")]
    [InlineData("tar -cf /archive", "d/child /d")]
    [InlineData("tar -cf /archive", "/d d/child")]
    public async Task Creation_RejectsConflictingMemberDestinations(string create, string operands)
    {
        var tree = EndToEndHarness.BuildTree([
            ("/work/a.txt", "local"), ("/a.txt", "root"),
            ("/work/d/child", "child"), ("/d", "file")]);

        await using var result = await EndToEndHarness.RunScriptAsync($"cd /work && {create} {operands}", tree);

        Assert.Equal(create.StartsWith("zip ", StringComparison.Ordinal) ? 16 : 1, result.ExitCode);
        Assert.Contains("conflicting archive member", result.StdErr);
    }

    [Theory]
    [InlineData("zip -r /archive", "unzip /archive")]
    [InlineData("tar -cf /archive", "tar -xf /archive")]
    public async Task Creation_MergesDirectoriesWithDistinctFiles(string create, string extract)
    {
        var tree = EndToEndHarness.BuildTree([
            ("/work/d/local", "local"), ("/d/root", "root")]);
        var script = $"cd /work && {create} d /d && mkdir /copy && cd /copy && {extract}";

        await using var result = await EndToEndHarness.RunScriptAsync(script, tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal("local", await EndToEndHarness.ReadFileAsync(result.Host, "/copy/d/local"));
        Assert.Equal("root", await EndToEndHarness.ReadFileAsync(result.Host, "/copy/d/root"));
    }

    [Theory]
    [InlineData("zip -r /archive d /d")]
    [InlineData("tar -cf /archive d /d")]
    [InlineData("zip -r /archive d d/../d /d")]
    [InlineData("tar -cf /archive d d/../d /d")]
    [InlineData("tar -cf /archive -T /paths")]
    public async Task Creation_RejectsConflictsBelowDirectoryInputs(string create)
    {
        var tree = EndToEndHarness.BuildTree([
            ("/work/d/nested/file", "local"), ("/d/nested/file", "root"),
            ("/paths", "d\n/d\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync($"cd /work && {create}", tree);

        Assert.Equal(create.StartsWith("zip ", StringComparison.Ordinal) ? 16 : 1, result.ExitCode);
        Assert.Contains("conflicting archive member: d/nested/file", result.StdErr);
    }

    [Fact]
    public async Task Zip_WithoutRecursionIgnoresConflictsInUnselectedChildren()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/work/d/file", "unselected"), ("/d/file", "selected")]);
        await using var result = await EndToEndHarness.RunScriptAsync(
            "cd /work && zip /archive d /d/file && mkdir /copy && cd /copy && unzip /archive", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal("selected", await EndToEndHarness.ReadFileAsync(result.Host, "/copy/d/file"));
    }

    [Theory]
    [InlineData("tar -cf /archive .", "tar -tf /archive")]
    [InlineData("tar -czf /archive .", "tar -tzf /archive")]
    public async Task Creation_EmptyWorkingDirectoryProducesValidTar(string create, string list)
    {
        var tree = EndToEndHarness.BuildTree(["/tmp/empty"], []);

        await using var result = await EndToEndHarness.RunScriptAsync($"cd /tmp/empty && {create} && {list}", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("zip -r /archive", "unzip /archive")]
    [InlineData("tar -cf /archive", "tar -xf /archive")]
    public async Task CreationAfterCd_PreservesRelativePrefixesAndAbsoluteOperands(string create, string extract)
    {
        var tree = EndToEndHarness.BuildTree(
            ["/tmp/package/word/empty"],
            [
                ("/tmp/package/[Content_Types].xml", "manifest"),
                ("/tmp/package/word/document.xml", "document"),
                ("/tmp/package/absolute/file.txt", "absolute")
            ]);
        var script = string.Join('\n',
            "cd /tmp/package &&",
            $"{create} '[Content_Types].xml' ./word word/document.xml /tmp/package/absolute &&",
            "mkdir /copy && cd /copy &&",
            extract);

        await using var result = await EndToEndHarness.RunScriptAsync(script, tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal("manifest", await EndToEndHarness.ReadFileAsync(result.Host, "/copy/[Content_Types].xml"));
        Assert.Equal("document", await EndToEndHarness.ReadFileAsync(result.Host, "/copy/word/document.xml"));
        Assert.True(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/copy/word/empty"));
        Assert.Equal("absolute", await EndToEndHarness.ReadFileAsync(result.Host, "/copy/tmp/package/absolute/file.txt"));
    }

    [Theory]
    [InlineData("zip /archive file.txt", "unzip /archive")]
    [InlineData("zip -r /archive .", "unzip /archive")]
    [InlineData("tar -cf /archive file.txt", "tar -xf /archive")]
    [InlineData("tar -cf /archive .", "tar -xf /archive")]
    public async Task CreationAfterCd_PlacesFileAtArchiveRoot(string create, string extract)
    {
        var tree = EndToEndHarness.BuildTree([("/tmp/package/file.txt", "content")]);
        var script = string.Join('\n',
            "cd /tmp/package &&",
            $"{create} &&",
            "mkdir /copy && cd /copy &&",
            extract);

        await using var result = await EndToEndHarness.RunScriptAsync(script, tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal("content", await EndToEndHarness.ReadFileAsync(result.Host, "/copy/file.txt"));
        Assert.False(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/copy/tmp"));
    }
}
