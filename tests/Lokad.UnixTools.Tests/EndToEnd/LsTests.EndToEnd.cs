using Lokad.ContentAddr.Memory;
using Lokad.UnixTools;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class LsTestsEndToEnd
{
    [Fact]
    public async Task Ls_ListsDirectory()
    {
        var tree = EndToEndHarness.BuildTree(
            ["/docs"],
            [("/readme.md", "readme")]);

        await using var result = await EndToEndHarness.RunScriptAsync("ls /", tree);

        Assert.Equal("docs\nreadme.md\n", result.StdOut);
    }

    [Theory]
    [InlineData("ls /dir", "visible\n")]
    [InlineData("ls -A /dir", ".hidden\nvisible\n")]
    [InlineData("ls --almost-all /dir", ".hidden\nvisible\n")]
    [InlineData("ls --all /dir", ".hidden\nvisible\n")]
    [InlineData("ls -al /dir", "-rwxrwxrwx 1 .hidden\n-rwxrwxrwx 2 visible\n")]
    [InlineData("ls -Al /dir", "-rwxrwxrwx 1 .hidden\n-rwxrwxrwx 2 visible\n")]
    [InlineData("ls /dir/.hidden", "/dir/.hidden\n")]
    public async Task Ls_HiddenEntryOptions(string script, string expectedOutput)
    {
        var tree = EndToEndHarness.BuildTree([
            ("/dir/.hidden", "x"),
            ("/dir/visible", "xx")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync(script, tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expectedOutput, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("ls -all /dir", 2, "", "ls: ambiguous option `-all`; use `-al` or `--all`\n")]
    [InlineData("ls -- -all", 0, "-all\n", "")]
    public async Task Ls_RejectsAmbiguousAllButAllowsLiteralOperand(string script, int expectedExitCode, string expectedOutput, string expectedError)
    {
        var tree = EndToEndHarness.BuildTree([("/dir/file", "x"), ("/-all", "x")]);

        await using var result = await EndToEndHarness.RunScriptAsync(script, tree);

        Assert.Equal(expectedExitCode, result.ExitCode);
        Assert.Equal(expectedOutput, result.StdOut);
        Assert.Equal(expectedError, result.StdErr);
    }

    [Fact]
    public async Task Ls_AlmostAllDistinguishesEmptyAndHiddenOnlyDirectories()
    {
        var tree = EndToEndHarness.BuildTree(["/empty"], [("/hidden/.keep", "")]);

        await using var result = await EndToEndHarness.RunScriptAsync("""
            for folder in /empty /hidden; do
              if [ -z "$(ls -A "$folder")" ]; then
                echo "$folder: empty"
              else
                echo "$folder: nonempty"
              fi
            done
            """.ReplaceLineEndings("\n"), tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("/empty: empty\n/hidden: nonempty\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task Ls_LongFormatShowsSizes()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "data")]);

        await using var result = await EndToEndHarness.RunScriptAsync("ls -l /file.txt", tree);

        Assert.Equal("-rwxrwxrwx 4 /file.txt\n", result.StdOut);
    }

    [Fact]
    public async Task Ls_EscapeOptionWorksInLongOptionGroup()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/file with\\slash.txt", "data")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("ls -lb /", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("-rwxrwxrwx 4 file\\ with\\\\slash.txt\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Ls_LongFormatShowsReplayedBlobDiffSize()
    {
        var store = new MemoryStore();
        var content = "payload\n"u8.ToArray();
        using var writer = store.StartWriting();
        await writer.WriteAsync(content, CancellationToken.None);
        var written = await writer.CommitAsync(CancellationToken.None);
        var host = new BasicShellHost(
            TreeSource.Empty(), StandardShellTools.Registry,
            store,
            diffs:
            [
                new DiffTreeChange(
                    TreeChangeKind.FileCreated,
                    new ShellPath("/out.txt"),
                    DiffContentSource.FromBlob(store[written.Hash], content.Length))
            ], ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));

        await using var result = await EndToEndHarness.RunScriptAsync("ls -l /out.txt", host);

        Assert.Equal("-rwxrwxrwx 8 /out.txt\n", result.StdOut);
    }

    [Fact]
    public async Task Ls_HumanSize()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", new string('a', 2048))]);

        await using var result = await EndToEndHarness.RunScriptAsync("ls -lh /file.txt", tree);

        Assert.Equal("-rwxrwxrwx 2K /file.txt\n", result.StdOut);
    }

    [Fact]
    public async Task Ls_LongFormatShowsReadOnlyDirectoryPermissions()
    {
        var tree = TreeSource.Source(
            TreeSource.Directory("docs", FileTreePermission.ReadOnly));

        await using var result = await EndToEndHarness.RunScriptAsync("ls -l /", tree);

        Assert.Equal("dr-xr-xr-x 0 docs\n", result.StdOut);
    }

    [Fact]
    public async Task Ls_LongDirectoryAsEntryDoesNotExpandDirectory()
    {
        var tree = EndToEndHarness.BuildTree(
            ["/tmp"],
            [("/tmp/script.sh", "echo hi\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("ls -ld /tmp", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("drwxrwxrwx 0 /tmp\n", result.StdOut);
        Assert.Equal("", result.StdErr);
    }

    [Fact]
    public async Task Ls_SortsBySize()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/b.txt", new string('b', 10)),
            ("/a.txt", "a")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("ls -S /", tree);

        Assert.Equal("b.txt\na.txt\n", result.StdOut);
    }

    [Fact]
    public async Task Ls_GlobListsMatchingIonFiles()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/a.sample", "a"),
            ("/b.sample", "b"),
            ("/note.txt", "n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("cd /; ls *.sample", tree);

        Assert.Equal("a.sample\nb.sample\n", result.StdOut);
    }

    [Fact]
    public async Task Ls_GlobStarWithDirectoryShowsHeaders()
    {
        var tree = EndToEndHarness.BuildTree(
            ["/dir"],
            [
                ("/dir/a.sample", "a"),
                ("/b.sample", "b")
            ]);

        await using var result = await EndToEndHarness.RunScriptAsync("cd /; ls *", tree);

        Assert.Equal("b.sample:\nb.sample\n\ndir:\na.sample\n", result.StdOut);
    }

    [Fact]
    public async Task Ls_DirectoryAsEntryDistinguishesPathSpellings()
    {
        var tree = EndToEndHarness.BuildTree(
            ["/clean/GroupA", "/clean/Groupa"],
            [
                ("/clean/GroupA/a.sample", "a"),
                ("/clean/Groupa/b.sample", "b")
            ]);

        await using var result = await EndToEndHarness.RunScriptAsync(
            "ls -ld /clean/GroupA /clean/Groupa 2>/dev/null",
            tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
            "drwxrwxrwx 0 /clean/GroupA\n" +
            "drwxrwxrwx 0 /clean/Groupa\n",
            result.StdOut);
        Assert.Equal("", result.StdErr);
    }

    [Fact]
    public async Task Ls_TimeStyleFormatsLongOutput()
    {
        var tree = EndToEndHarness.BuildTree(
            Array.Empty<(string Path, DateTimeOffset ModifiedAt)>(),
            [
                ("/file.txt", "data", new DateTimeOffset(2024, 01, 02, 03, 04, 05, TimeSpan.Zero))
            ]);

        await using var result = await EndToEndHarness.RunScriptAsync(
            "ls -lt --time-style='+%Y-%m-%d %H:%M:%S' /file.txt",
            tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
            "-rwxrwxrwx 4 2024-01-02 03:04:05 /file.txt\n",
            result.StdOut);
        Assert.Equal("", result.StdErr);
    }

    [Theory]
    [InlineData("ls --full-time -dh /dir", "drwxrwxrwx 0 2024-01-02 03:04:05.000000000 +0000 /dir\n")]
    [InlineData("ls -- --full-time", "--full-time\n")]
    [InlineData("ls --full-time -- --full-time", "-rwxrwxrwx 4 2024-01-02 03:04:05.000000000 +0000 --full-time\n")]
    public async Task Ls_FullTimeRespectsDirectoryOptionsAndEndOfOptions(string script, string expectedOutput)
    {
        var modifiedAt = new DateTimeOffset(2024, 01, 02, 03, 04, 05, TimeSpan.Zero);
        var tree = EndToEndHarness.BuildTree(
            [("/dir", modifiedAt)],
            [("/--full-time", "data", modifiedAt)]);

        await using var result = await EndToEndHarness.RunScriptAsync(script, tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expectedOutput, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task Ls_RecursiveListsSubdirectories()
    {
        var tree = EndToEndHarness.BuildTree(
            ["/dir"],
            [("/dir/file.txt", "data")]);

        await using var result = await EndToEndHarness.RunScriptAsync("ls -R /", tree);

        Assert.Contains("/:\n", result.StdOut);
        Assert.Contains("dir:\n", result.StdOut);
        Assert.Contains("file.txt\n", result.StdOut);
    }
}
