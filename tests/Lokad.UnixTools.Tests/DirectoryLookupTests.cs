using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tools.Rg;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed class DirectoryLookupTests
{

    [Theory]
    [InlineData("grep", false)]
    [InlineData("grep", true)]
    [InlineData("rg", false)]
    [InlineData("rg", true)]
    public async Task RecursiveSearchPreservesLookupsAndListingSnapshots(string command, bool includeSnapshot)
    {
        var files = new MockFileSystem();
        files.AddFile("/physical/dir/nested/input", "match\n");
        var selected = await files.ResolveFileAsync(
            new FilePathLookup(new ShellPath("/physical/dir/nested/input"), FileLinkFollowing.Follow), CancellationToken.None);
        files.AddFile("/physical/dir/nested/input", "replacement\n");
        var host = new TestOperationVisitor([]) { FileHost = files, PathResolutions = [selected], RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        host.EnqueueDirectoryEntries([new DirectoryEntry("nested", FilePathKind.Directory)]);
        host.EnqueueDirectoryEntries([
            new DirectoryEntry("input", FilePathKind.File) { Snapshot = includeSnapshot ? selected.File?.Snapshot : null },
            new DirectoryEntry("directory-link", FilePathKind.SymbolicLink),
            new DirectoryEntry("dangling", FilePathKind.SymbolicLink)]);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        const string operand = "alias/../dir";
        string[] arguments = command == "grep" ? ["-r", "match", operand] : ["match", operand];
        var invocation = new CommandInvocation(command, arguments.Select(ShellValue.FromText).ToArray(),
            new ShellPath("/work"), [], null, null, null);
        var tool = Assert.IsAssignableFrom<IShellTool>(command == "grep" ? SearchTestTools.ParseGrep(invocation) : SearchTestTools.ParseRg(invocation));

        Assert.Equal(0, await tool.ExecuteAsync(new LoggingShellHost(host), CancellationToken.None));

        Assert.Equal(new[] { "/work/alias/../dir", "/work/alias/../dir/nested" }, host.DirectoryListingRequests.Select(path => path.Path));
        Assert.All(host.DirectoryListingRequests, path => Assert.Equal(FileLinkFollowing.Follow, path.LinkFollowing));
        Assert.Single(host.PathInfoRequests);
        var captures = host.ResolutionBatches.SelectMany(batch => batch).Select(path => path.Path);
        var expectedCaptures = new List<string> { "/work/alias/../dir" };
        if (!includeSnapshot)
            expectedCaptures.Add("/work/alias/../dir/nested/input");
        Assert.Equal(expectedCaptures, captures);
        Assert.Equal("alias/../dir/nested/input:match\n", Utf8Text.Decode(Assert.Single(host.Appends).Content));
        Assert.Equal(0, files.OpenFileCount);
    }
}
