using System.Text;
using System.Threading;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tests.EndToEnd;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class RecursiveDirectoryTransferTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RejectsUnprovenCanonicalCopyDestinationsBeforeCreatingDirectories(bool knownIdentities)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Missing));
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        var scope = new object();
        foreach (var key in new[] { "physical", "lexical" })
            host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Directory,
                new FileMetadata(null, DateTimeOffset.UnixEpoch, FileAccessRights.Read, null, null, null, null,
                    knownIdentities ? new FileIdentity(scope, key) : null)));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var invocation = new CommandInvocation("cp", [ShellValue.FromText("-r"), ShellValue.FromText("/src"),
            ShellValue.FromText("/link/../new")], ShellPath.Root, [], null, null, null);
        var tool = Assert.IsType<Cp>(Cp.TryParse(invocation));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Contains("Cannot safely modify", Encoding.UTF8.GetString(Assert.Single(host.Appends).Content));
        Assert.Empty(host.DirectoryCreationRequests);
        Assert.Empty(host.DirectoryListingRequests);
    }

    [Theory]
    [InlineData("cp -r", "/missing/../new", 1)]
    [InlineData("mv", "/missing/../new", 1)]
    [InlineData("cp -r", "/file/../new", 1)]
    [InlineData("mv", "/file/./new", 1)]
    [InlineData("cp -r", "/parent/../new/", 0)]
    [InlineData("mv", "/parent/../new/", 0)]
    public async Task DirectoryCreationPreservesTheDestinationTraversal(string command, string destination, int exitCode)
    {
        var tree = EndToEndHarness.BuildTree(["/parent"], [("/src/child", "copy"), ("/file", "keep")]);

        await using var result = await EndToEndHarness.RunScriptAsync($"{command} /src {destination}", tree);

        Assert.Equal(exitCode, result.ExitCode);
        if (exitCode == 0)
            Assert.Equal("copy", await EndToEndHarness.ReadFileAsync(result.Host, "/new/child"));
        else
            Assert.Empty(result.Host.FileTree.GetDiff().Changes);
    }

    [Theory]
    [InlineData("/src", "/src/copy")]
    [InlineData("/src", "/src/nested")]
    [InlineData("/src", "/src")]
    [InlineData("/src", "/")]
    [InlineData("./src/", "src/../src/copy")]
    [InlineData("/", "/copy")]
    [InlineData("/", "/src")]
    [InlineData("/", "/")]
    public async Task RejectsSourceSubtreeBeforeMutation(string source, string destination)
    {
        foreach (var command in new[] { "cp -r", "mv" })
        {
            var tree = EndToEndHarness.BuildTree(["/src/nested"], [("/src/file", "keep")]);
            await using var result = await EndToEndHarness.RunScriptAsync($"{command} {source} {destination}", tree);

            Assert.Equal(1, result.ExitCode);
            Assert.NotEmpty(result.StdErr);
            Assert.Empty(result.Host.FileTree.GetDiff().Changes);
        }
    }

    [Theory]
    [InlineData("cp", "-R")]
    [InlineData("cp", "-rn")]
    [InlineData("mv", "-n")]
    public async Task FlagsDoNotAllowCopyingIntoMissingDescendant(string command, string flag)
    {
        var tree = EndToEndHarness.BuildTree([], [("/src/file", "keep")]);
        await using var result = await EndToEndHarness.RunScriptAsync($"{command} {flag} /src /src/copy", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.NotEmpty(result.StdErr);
        Assert.Empty(result.Host.FileTree.GetDiff().Changes);
    }

    [Theory]
    [InlineData("cp -r /src /src-copy", "/src-copy/file.txt")]
    [InlineData("mv /src /src-copy", "/src-copy/file.txt")]
    [InlineData("cp -r /src /src2", "/src2/src/file.txt")]
    [InlineData("mv /src /src2", "/src2/src/file.txt")]
    public async Task AllowsSiblingWithSameNamePrefix(string script, string target)
    {
        var tree = EndToEndHarness.BuildTree(["/src2"], [("/src/file.txt", "content\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync(script, tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal("content\n", await EndToEndHarness.ReadFileAsync(result.Host, target));
    }

    [Theory]
    [InlineData("cp -r /src/./ /out/", "/out/file")]
    [InlineData("cd /src; cp -r . /out/", "/out/file")]
    [InlineData("cp -r /src/ /out/", "/out/src/file")]
    [InlineData("cp -r /src/child/.. /out", "/out/file")]
    [InlineData("cp -r /src/child/../. /out", "/out/file")]
    [InlineData("cp -r /src /out/child/..", "/out/src/file")]
    [InlineData("cp -r /src /out/child/../new", "/out/new/file")]
    [InlineData("cp -r --parents /src/child/.. /out", "/out/src/file")]
    [InlineData("cp --parents /src/file /out/child/..", "/out/src/file")]
    public async Task CopyPreservesDirectoryOperandSemantics(string script, string target)
    {
        var tree = EndToEndHarness.BuildTree(["/src/child", "/out/child"], [("/src/file", "content")]);

        await using var result = await EndToEndHarness.RunScriptAsync(script, tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal("content", await EndToEndHarness.ReadFileAsync(result.Host, target));
    }

    [Fact]
    public async Task CopyMergesDirectoryContentsIncludingHiddenAndNestedFiles()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/src/.hidden", "hidden"), ("/src/nested/file", "nested"), ("/out/keep", "keep")]);

        await using var result = await EndToEndHarness.RunScriptAsync("cp -r /src/. /out/", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal("hidden", await EndToEndHarness.ReadFileAsync(result.Host, "/out/.hidden"));
        Assert.Equal("nested", await EndToEndHarness.ReadFileAsync(result.Host, "/out/nested/file"));
        Assert.Equal("keep", await EndToEndHarness.ReadFileAsync(result.Host, "/out/keep"));
    }

    [Theory]
    [InlineData("mv -n /src /")]
    [InlineData("mv -n /src /src/nested")]
    public async Task NoClobberStillSkipsExistingTarget(string script)
    {
        var tree = EndToEndHarness.BuildTree(["/src/nested/src"], [("/src/file.txt", "content\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync(script, tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Empty(result.Host.FileTree.GetDiff().Changes);
    }

    [Theory]
    [InlineData("cp -r /src /other /src/nested")]
    [InlineData("mv /src /other /src/nested")]
    public async Task RejectedSourceDoesNotPreventOtherOperands(string script)
    {
        var tree = EndToEndHarness.BuildTree(["/src/nested"], [("/other/file.txt", "content\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync(script, tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("to itself or a subdirectory", result.StdErr);
        Assert.False(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/src/nested/src"));
        Assert.Equal("content\n", await EndToEndHarness.ReadFileAsync(result.Host, "/src/nested/other/file.txt"));
    }
}
