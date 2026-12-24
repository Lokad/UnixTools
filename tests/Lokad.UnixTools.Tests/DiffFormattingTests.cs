using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class DiffFormattingTests
{
    [Theory]
    [InlineData("", "A\nA\n", "B\nA\nB\n", "0a1\n> B\n2c3\n< A\n---\n> B\n")]
    [InlineData("", "B\nA\nB\n", "A\nA\n", "1d0\n< B\n3c2\n< B\n---\n> A\n")]
    [InlineData("", "\n\n", "B\n\nB\n", "0a1\n> B\n2c3\n< \n---\n> B\n")]
    [InlineData("", "A\nA", "B\nA\nB", "0a1\n> B\n2c3\n< A\n\\ No newline at end of file\n---\n> B\n\\ No newline at end of file\n")]
    [InlineData("-u -La -Lb", "A\nA\n", "B\nA\nB\n", "--- a\n+++ b\n@@ -1,2 +1,3 @@\n+B\n A\n-A\n+B\n")]
    [InlineData("-i", "A\nC\nA\nA\na\nA\nA\nD\nA\nC\nA\n", "D\na\n",
        "1,7d0\n< A\n< C\n< A\n< A\n< a\n< A\n< A\n10,11d2\n< C\n< A\n")]
    [InlineData("-i", "A\n\nA\nC\nD\n", "a\n\n\nB\na\nB\n\nA\nC\nC\n\nB\n\n\na\n",
        "2a3,7\n> \n> B\n> a\n> B\n> \n5c10,15\n< D\n---\n> C\n> \n> B\n> \n> \n> a\n")]
    [InlineData("-dd --minimal", "A\nA\n", "B\nA\nB\n", "0a1\n> B\n2c3\n< A\n---\n> B\n")]
    [InlineData("--speed-large-files -H", "A\nA\n", "B\nA\nB\n", "0a1\n> B\n2c3\n< A\n---\n> B\n")]
    [InlineData("-dH", "A\nA\n", "B\nA\nB\n", "0a1\n> B\n2c3\n< A\n---\n> B\n")]
    [InlineData("--speed-large-files --minimal", "A\nA\n", "B\nA\nB\n", "0a1\n> B\n2c3\n< A\n---\n> B\n")]
    public async Task RepeatedLinesUseGnuHunkBoundaries(string flags, string left, string right, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", left);
        host.AddFile("/b", right);
        var tool = Assert.IsType<Diff>(Diff.TryParse(BuildInvocation("diff", [.. flags.Split(' ', StringSplitOptions.RemoveEmptyEntries), "a", "b"])));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-p -U0")]
    [InlineData("-U0 -p")]
    [InlineData("-pp --show-c-function -U0")]
    [InlineData("-F^first -p -U0")]
    [InlineData("-p -F^first -U0")]
    public async Task CFunctionsCompeteWithAllPatternsForTheNearestHeading(string flags) =>
        await CheckHeadingsAsync(flags, "first\nvoid f() {\n  body\n  old\n", "first\nvoid f() {\n  body\n  new\n",
            "--- a\n+++ b\n@@ -4 +4 @@ void f() {\n-  old\n+  new\n");

    [Theory]
    [InlineData("éclair")]
    [InlineData("$var")]
    [InlineData("_start")]
    public async Task CFunctionsUseTraditionalContextByDefaultWithoutAnEngine(string heading)
    {
        var host = new MockFileSystem();
        var prefix = heading + "\n#x\n2\n hi\n";
        host.AddFile("/a", prefix + "old\n");
        host.AddFile("/b", prefix + "new\n");
        var tool = Assert.IsType<Diff>(Diff.TryParse(BuildInvocation("diff", "-p", "-La", "-Lb", "a", "b")));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.StartsWith("*** a\n--- b\n*************** " + heading + "\n*** 2,5 ****\n",
            host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-F^a", " a")]
    [InlineData("-F ^b", " b")]
    [InlineData("-F^a -F^a", " a")]
    [InlineData("-F^a --show-function-line=^b", " b")]
    [InlineData("--show-function-line ^b -F^a", " b")]
    [InlineData("-F^a -F^b -F^a", " b")]
    [InlineData("-F^A -i", "")]
    [InlineData("-F^", " ")]
    [InlineData("-F^missing", "")]
    [InlineData("-I^a -F^b", " b")]
    public async Task FunctionPatternsAccumulateIndependentlyOfIgnoredChanges(string flags, string heading)
    {
        await CheckHeadingsAsync("-U0 " + flags, "a\nb\n\nold\n", "a\nb\n\nnew\n",
            "--- a\n+++ b\n@@ -4 +4 @@" + heading + "\n-old\n+new\n");
    }

    [Theory]
    [InlineData("-U1 -F.", "--- a\n+++ b\n@@ -2,2 +2,2 @@ a\n b\n-old\n+new\n")]
    [InlineData("-C1 -F.", "*** a\n--- b\n*************** a\n*** 2,3 ****\n  b\n! old\n--- 2,3 ----\n  b\n! new\n")]
    [InlineData("-U2 -F.", Unified + " a\n b\n-old\n+new\n")]
    [InlineData("--normal -p", "3c3\n< old\n---\n> new\n")]
    [InlineData("-F.", "3c3\n< old\n---\n> new\n")]
    public async Task FunctionHeadingsExcludeHunkContextAndDoNotSelectAStyle(string flags, string expected) =>
        await CheckHeadingsAsync(flags, "a\nb\nold\n", "a\nb\nnew\n", expected);

    [Fact]
    public async Task FunctionHeadingSurvivesLargeStreamingPrefixAndTracksLaterInsertions()
    {
        var prefix = " \tproc main \r\n" + new string('\n', 180_000);
        await CheckHeadingsAsync("-U0 -Fproc", prefix + "old\nx\nproc two\nend\n",
            prefix + "new\nx\nproc two\nadded\nend\n",
            "--- a\n+++ b\n@@ -180002 +180002 @@ proc main\n-old\n+new\n@@ -180004,0 +180005 @@ proc two\n+added\n");
    }

    [Fact]
    public async Task FunctionHeadingMatchesFullLineButRetainsOnlyFortyBytes()
    {
        var prefix = "  " + new string('x', 100_000) + "marker\n";
        await CheckHeadingsAsync("-U0 -Fmarker", prefix + "old\n", prefix + "new\n",
            "--- a\n+++ b\n@@ -2 +2 @@ " + new string('x', 40) + "\n-old\n+new\n");
    }

    [Theory]
    [InlineData(true, "-Fok -F[", "Invalid regular expression")]
    [InlineData(false, "-Fok", "engine is required")]
    public async Task InvalidFunctionPatternsFailBeforeOpeningFiles(bool enabled, string flags, string diagnostic)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsType<Diff>(Diff.TryParse(BuildInvocation("diff",
            [.. flags.Split(' '), "missing", "other"]), enabled ? Examples.PcreNetUnixRegexEngine.Instance : null,
            UnixRegexTextMode.Utf8));
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains(diagnostic, host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.ResolutionBatches);
    }

    private static async Task CheckHeadingsAsync(string flags, string left, string right, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", left);
        host.AddFile("/b", right);
        var tool = Assert.IsType<Diff>(Diff.TryParse(BuildInvocation("diff",
            [.. flags.Split(' '), "-La", "-Lb", "a", "b"]), Examples.PcreNetUnixRegexEngine.Instance,
            UnixRegexTextMode.Utf8));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    private const string Unified = "--- a\n+++ b\n@@ -1,3 +1,3 @@\n";
    private const string Context = "*** a\n--- b\n***************\n*** 1,3 ****\n";

    [Theory]
    [InlineData("-U1", Unified + " \n-\n+new\n  \n")]
    [InlineData("-U1 --suppress-blank-empty", Unified + "\n-\n+new\n  \n")]
    [InlineData("--suppress-blank-empty -U1 --suppress-blank-empty", Unified + "\n-\n+new\n  \n")]
    [InlineData("-Tu --suppress-blank-empty", Unified + "\n-\n+\tnew\n\t \n")]
    [InlineData("-c --suppress-blank-empty", Context + "\n!\n   \n--- 1,3 ----\n\n! new\n   \n")]
    [InlineData("-cT --suppress-blank-empty", Context + "\n!\n \t \n--- 1,3 ----\n\n!\tnew\n \t \n")]
    [InlineData("--suppress-blank-empty", "2c2\n<\n---\n> new\n")]
    [InlineData("-T --suppress-blank-empty", "2c2\n<\n---\n>\tnew\n")]
    public async Task SuppressBlankEmptyKeepsChangeMarkersAndNonemptyWhitespace(string flags, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "\n\n \n");
        host.AddFile("/b", "\nnew\n \n");
        var tool = Assert.IsType<Diff>(Diff.TryParse(BuildInvocation("diff",
            [.. flags.Split(' '), "-La", "-Lb", "a", "b"])));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }
}
