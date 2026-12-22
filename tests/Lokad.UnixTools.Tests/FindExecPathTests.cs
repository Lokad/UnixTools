using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tests.EndToEnd;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed class FindExecPathTests
{
    [Theory]
    [InlineData(";", 3)]
    [InlineData("+", 2)]
    public async Task ExecDirUsesTheContainingDirectoryAndLocalNames(string terminator, int count)
    {
        var host = new MockFileSystem();
        host.AddFile("/work/x/a", "");
        host.AddFile("/work/x/-b", "");
        host.AddFile("/work/y/a", "");
        var invocation = new CommandInvocation("find",
            new[] { "x/a", "x/-b", "y/a", "-execdir", "capture", "{}", terminator }.Select(ShellValue.FromText).ToArray(),
            new ShellPath("/work"), [new EnvironmentVariable("PATH", ShellValue.FromText("/bin:/usr/bin"))],
            null, null, null);
        var tool = Assert.IsType<Find>(Find.TryParse(invocation));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(count, host.CommandInvocations.Count);
        Assert.Equal<string>(["/work/x:./a", "/work/x:./-b", "/work/y:./a"],
            host.CommandInvocations.SelectMany(child => child.Arguments.Select(arg =>
                child.CurrentDirectory.Path + ":" + arg.ToUtf8String())));
        Assert.All(host.CommandInvocations, child => Assert.Equal(invocation.Environment, child.Environment));
    }

    [Theory]
    [InlineData("/", "/", "/")]
    [InlineData(".", "/work", "./.")]
    [InlineData("x/", "/work", "./x/")]
    [InlineData("x/.", "/work/x", "./.")]
    [InlineData("/work/x/a", "/work/x", "./a")]
    public async Task ExecDirExpandsEmbeddedPlaceholders(string source, string cwd, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/work/x/a", "");
        var invocation = new CommandInvocation("find",
            new[] { source, "-maxdepth", "0", "-execdir", "capture", "path={}", ";" }.Select(ShellValue.FromText).ToArray(),
            new ShellPath("/work"), [], null, null, null);
        var tool = Assert.IsType<Find>(Find.TryParse(invocation));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        var child = Assert.Single(host.CommandInvocations);
        Assert.Equal(cwd, child.CurrentDirectory.Path);
        Assert.Equal("path=" + expected, Assert.Single(child.Arguments).ToUtf8String());
    }

    [Theory]
    [InlineData("")]
    [InlineData("/bin:")]
    [InlineData("bin:/bin")]
    [InlineData("/bin:.:/usr/bin")]
    public async Task ExecDirValidatesPathBeforeVisiting(string path)
    {
        var host = new MockFileSystem();
        var invocation = new CommandInvocation("find",
            new[] { ".", "-execdir", "capture", "{}", "+" }.Select(ShellValue.FromText).ToArray(),
            ShellPath.Root, [new EnvironmentVariable("PATH", ShellValue.FromText(path))], null, null, null);
        var error = Assert.IsType<Error>(Find.TryParse(invocation));
        Assert.Equal(1, await error.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("PATH", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.ResolutionBatches);
        Assert.Empty(host.CommandInvocations);
    }

    [Theory]
    [InlineData("+")]
    [InlineData(@"\;")]
    public async Task ExecDirDispatchReadsFilesRelativeToEachParent(string terminator)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "find x/a y/a -execdir cat {} " + terminator,
            EndToEndHarness.BuildTree([("/x/a", "X"), ("/y/a", "Y"), ("/a", "wrong")]));
        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal("XY", result.StdOut);
    }

    [Fact]
    public async Task SemicolonDoesNotInventAPathOperand()
    {
        await using var result = await EndToEndHarness.RunScriptAsync(@"find a -exec rm b \;",
            EndToEndHarness.BuildTree([("/a", "xx"), ("/b", "B")]));
        var host = result.Host;
        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Empty(result.StdErr);
        Assert.Equal("xx", await EndToEndHarness.ReadFileAsync(host, "/a"));
        Assert.False(await EndToEndHarness.FileExistsAsync(host, "/b"));
    }

    [Fact]
    public async Task SemicolonExpandsEveryOccurrenceAndPreservesRawArguments()
    {
        var host = new MockFileSystem();
        host.AddFile("/a{}", "xx");
        var raw = ShellValue.FromBytes(new byte[] { 0xff, (byte)'{', (byte)'}' });
        var invocation = new CommandInvocation("find",
            [.. new[] { "a{}", "-exec", "pre{}", "", "+", "{}:{}", "{}", @"\;" }.Select(ShellValue.FromText),
                raw, ShellValue.FromText(";")], ShellPath.Root, [], null, null, null);

        Assert.Equal(0, await Assert.IsType<Find>(Find.TryParse(invocation)).ExecuteAsync(host, CancellationToken.None));

        var child = Assert.Single(host.CommandInvocations);
        Assert.Equal("prea{}", child.CommandName);
        Assert.Equal<string>(["", "+", "a{}:a{}", "a{}", @"\;"],
            child.Arguments.SkipLast(1).Select(a => a.ToUtf8String()));
        Assert.Equal(new byte[] { 0xff, (byte)'a', (byte)'{', (byte)'}' }, child.Arguments[^1].Bytes.ToArray());
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task BatchedPlaceholderCanSupplyTheCommandWord()
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "");
        host.AddFile("/b", "");
        var invocation = new CommandInvocation("find",
            new[] { "a", "b", "-exec", "{}", "+" }.Select(ShellValue.FromText).ToArray(),
            ShellPath.Root, [], null, null, null);
        var tool = Assert.IsType<Find>(Find.TryParse(invocation));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        var child = Assert.Single(host.CommandInvocations);
        Assert.Equal("a", child.CommandName);
        Assert.Equal("b", Assert.Single(child.Arguments).ToUtf8String());
    }

    [Theory]
    [InlineData("echo", "x", "+")]
    [InlineData("echo", "{}", "{}", "+")]
    [InlineData("echo", "pre{}", "{}", "+")]
    [InlineData("echo", "{}post", "+")]
    [InlineData("echo", "{}", "x", "+")]
    [InlineData(";")]
    public async Task InvalidExecDoesNotVisitOrDispatch(params string[] args)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "");
        host.BeforeGetPathInfo = _ => Assert.Fail("find visited a path before validating -exec");
        var invocation = new CommandInvocation("find",
            new[] { "a", "-exec" }.Concat(args).Select(ShellValue.FromText).ToArray(),
            ShellPath.Root, [], null, null, null);
        var error = Assert.IsType<Error>(Find.TryParse(invocation));
        Assert.Equal(1, await error.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.CommandInvocations);
        Assert.Contains("-exec", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(".", "./input", false)]
    [InlineData(".", "./input", true)]
    [InlineData("../work", "../work/input", false)]
    [InlineData("../work", "../work/input", true)]
    [InlineData("/work", "/work/input", false)]
    [InlineData("/work", "/work/input", true)]
    public async Task ExecPreservesTheTraversalSpellingWithoutChangingLookup(string root, string expected, bool batched)
    {
        var script = "cd /work; find " + ShellArgumentEscaping.EscapeArgument(root)
            + " -type f -exec sh -c 'printf %s \"$@\"' find-sh {} " + (batched ? "+" : "\\;");
        await using var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([("/work/input", "")]));

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal(expected, result.StdOut);
    }

    [Theory]
    [InlineData("./", "./\n./input\n")]
    [InlineData("../work/", "../work/\n../work/input\n")]
    public async Task ExecRetainsRootAndDescendantSpellings(string root, string expected)
    {
        var script = "cd /work; find " + ShellArgumentEscaping.EscapeArgument(root)
            + " -exec sh -c 'printf \"%s\\n\" \"$@\"' find-sh {} \\;";
        await using var result = await EndToEndHarness.RunScriptAsync(
            script, EndToEndHarness.BuildTree([("/work/input", "")]));

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal(expected, result.StdOut);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecPreservesEachRootAcrossRecursiveAndBatchedTraversal(bool batched)
    {
        var host = new MockFileSystem();
        host.AddFile("/work/a/nested/input", "a");
        host.AddFile("/work/b/input", "b");
        var tool = Assert.IsType<Find>(Find.TryParse(new CommandInvocation(
            "find",
            [ShellValue.FromText("./a"), ShellValue.FromText("../work/b"), ShellValue.FromText("-type"), ShellValue.FromText("f"), ShellValue.FromText("-exec"), ShellValue.FromText("capture"), ShellValue.FromText("{}"), ShellValue.FromText(batched ? "+" : ";")],
            currentDirectory: new ShellPath("/work"), [new EnvironmentVariable("PWD", ShellValue.FromText("/work"))], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(batched ? 1 : 2, host.CommandInvocations.Count);
        Assert.Equal<string>(
            ["./a/nested/input", "../work/b/input"],
            host.CommandInvocations.SelectMany(invocation => invocation.Arguments).Select(argument => argument.ToUtf8String()));
        Assert.All(host.CommandInvocations,
            invocation => Assert.Equal(new ShellPath("/work"), invocation.CurrentDirectory));
        Assert.True(host.FileExists("/work/a/nested/input"));
        Assert.True(host.FileExists("/work/b/input"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecChildrenCanReadRelativePathArguments(bool batched)
    {
        var script = "cd /work/nested; find ../inputs -type f -exec cat {} "
            + (batched ? "+" : "\\;");
        await using var result = await EndToEndHarness.RunScriptAsync(
            script,
            EndToEndHarness.BuildTree(["/work/nested"], [("/work/inputs/input", "payload")]));

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal("payload", result.StdOut);
    }
}
