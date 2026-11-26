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
        var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([("/work/input", "")]));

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
        var result = await EndToEndHarness.RunScriptAsync(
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
        var result = await EndToEndHarness.RunScriptAsync(
            script,
            EndToEndHarness.BuildTree(["/work/nested"], [("/work/inputs/input", "payload")]));

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal("payload", result.StdOut);
    }
}
