using Lokad.UnixTools.Hosting.Commands;
using Lokad.ContentAddr.Memory;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed class DirectoryListingToolTests
{
    [Theory]
    [InlineData("ls", "/dir")]
    [InlineData("find", "/dir")]
    [InlineData("find", "/dir -empty")]
    [InlineData("cp", "-r /dir /copy")]
    [InlineData("rm", "-r /dir")]
    [InlineData("du", "-s /dir")]
    [InlineData("tree", "/dir")]
    [InlineData("tar", "-cf /out.tar /dir")]
    [InlineData("zip", "-r /out.zip /dir")]
    public async Task TraversalReportsADirectoryReplacedBeforeListing(string command, string arguments)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/dir");
        fileSystem.BeforeListDirectory = path =>
        {
            if (path.Path == "/dir")
                fileSystem.AddFile("/dir", "replacement");
        };
        await using var basic = new BasicShellHost(TreeSource.Empty(), StandardShellTools.Registry,
            new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        var invocation = new CommandInvocation(command,
            arguments.Split(' ').Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
        Assert.True(StandardShellTools.Registry.TryCreateTool(basic, invocation, out var tool));
        Assert.NotNull(tool);

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.NotEqual(0, exitCode);
        Assert.Equal($"{command}: /dir: Not a directory\n", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("dir/../out/", "d/./x", "/out/d/x", "/dir/../out/d/./x")]
    [InlineData("out", "d/./x", "/out/d/x", "/out/d/./x")]
    [InlineData("dir/../out/", "/a/../x", "/x", "/a/../x")]
    public void ResolvingAnOperandKeepsDisplayAndTraversalSeparate(
        string directory, string name, string absolute, string lookup)
    {
        var parent = PathResolution.ResolveArgument(directory, ShellPath.Root);
        Assert.True(PathResolution.TryResolveArgument(name, parent, out var path));
        Assert.Equal(absolute, path.Absolute.Path);
        Assert.Equal(lookup, path.Lookup.Path);
        Assert.Equal(name, Utf8Text.Decode(path.Display));
        var physical = path.WithLinkFollowing(FileLinkFollowing.NoFollow);
        Assert.Equal(path.Lookup.EntryPath, physical.Lookup.EntryPath);
        Assert.Equal(path.Lookup, physical.WithDisplay(default).WithLinkFollowing(FileLinkFollowing.Follow).Lookup);
    }

    [Fact]
    public void ResolvingAboveRootDistinguishesReadAndMutation()
    {
        var parent = PathResolution.ResolveArgument("dir/..", ShellPath.Root);
        Assert.False(PathResolution.TryResolveArgument("../a", parent, out _));
        Assert.True(PathResolution.TryResolveReadArgument("../a", parent, out var read));
        Assert.Equal("/a", read.Absolute.Path);
        Assert.Equal("/dir/../../a", read.Lookup.Path);
    }

    [Theory]
    [InlineData("dir", "/dir/child")]
    [InlineData("./dir", "/./dir/child")]
    [InlineData("parent/../dir", "/parent/../dir/child")]
    public void AppendingAChildKeepsTheParentLookupAndChildPolicy(string parent, string lookup)
    {
        var path = PathResolution.ResolveArgument(parent, ShellPath.Root).Child("child", FileLinkFollowing.NoFollow);
        Assert.Equal("/dir/child", path.Absolute.Path);
        Assert.Equal(lookup, path.Lookup.Path);
        Assert.Equal(FileLinkFollowing.NoFollow, path.Lookup.LinkFollowing);
    }

    [Fact]
    public void ChildRequiresOneSegmentButDescendantSupportsNestedMembers()
    {
        var path = PathResolution.ResolveArgument("./dir", ShellPath.Root);
        Assert.False(path.TryChild("a/b", out _));
        Assert.Null(path.Absolute.TryChild("a/b"));
        Assert.Null(path.Absolute.TryDescendant(""));
        Assert.Null(path.Absolute.TryDescendant("../outside"));
        Assert.Equal("/dir/a/b", path.Absolute.TryDescendant("a/b")?.Path);
        Assert.Equal("/./dir/a/b", path.Descendant("a/b").Lookup.Path);
    }

    [Theory]
    [InlineData("du", "-a /dir")]
    [InlineData("tree", "-ah /dir")]
    [InlineData("ls", "-alR /dir")]
    [InlineData("find", "/dir")]
    [InlineData("cp", "-r /dir /copy")]
    [InlineData("rm", "-rf /dir")]
    [InlineData("tar", "-cf /out.tar /dir")]
    [InlineData("zip", "-r /out.zip /dir")]
    [InlineData("grep", "-Fr text /dir")]
    [InlineData("rg", "--files --hidden /dir")]
    public async Task InvalidEntryCannotEscapeTraversalOrAuthorizeParentRemoval(string command, string arguments)
    {
        var host = new MockFileSystem
        {
            ListingOverride = path =>
            {
                Assert.Equal("/dir", path.Path);
                return DirectoryListingResult.Success([
                    new DirectoryEntry(".", FilePathKind.Directory), new DirectoryEntry("..", FilePathKind.Directory),
                    new DirectoryEntry("ok", FilePathKind.File), new DirectoryEntry("a\tb", FilePathKind.File),
                    default
                ]);
            },
            BeforeDeleteDirectory = _ => Assert.Fail("Cannot delete the parent of an invalid entry")
        };
        host.AddFile("/dir/ok", "text\n");
        await using var basic = new BasicShellHost(TreeSource.Empty(), StandardShellTools.Registry,
            new MemoryStore(), ShellCaptureLimits.Standard, new Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        var invocation = new CommandInvocation(command, arguments.Split(' ').Select(ShellValue.FromText).ToArray(),
            ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
        Assert.True(StandardShellTools.Registry.TryCreateTool(basic, invocation, out var tool));
        Assert.NotNull(tool);

        Assert.NotEqual(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("Invalid directory entry name", host.GetOutput(FileDescriptor.StdErr));
        Assert.Single(host.DirectoryListingBatches);
        Assert.False(host.FileExists("/copy/ok"));
        Assert.Equal(command != "rm", host.FileExists("/dir/ok"));
        Assert.Equal(0, host.OpenFileCount);
    }
}
