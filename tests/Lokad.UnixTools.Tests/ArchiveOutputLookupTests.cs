using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed class ArchiveOutputLookupTests
{
    [Theory]
    [InlineData("tar", true)]
    [InlineData("tar", false)]
    [InlineData("zip", true)]
    [InlineData("zip", false)]
    public async Task RejectsOutputWhenItsParentDiffersOrCannotBeCompared(string command, bool knownIdentity)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        var fileSystem = new object();
        foreach (var key in new[] { "physical", "root" })
            host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Directory,
                new FileMetadata(0, default, FileAccessRights.Read | FileAccessRights.Write,
                    null, null, null, null, knownIdentity ? new FileIdentity(fileSystem, key) : null)));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var arguments = command == "tar" ? new[] { "-cf", "/alias/../input", "/physical/input" }
            : new[] { "/alias/../input", "/physical/input" };
        var invocation = new CommandInvocation(command, arguments.Select(ShellValue.FromText).ToArray(),
            ShellPath.Root, [], null, null, null);
        var tool = Assert.IsAssignableFrom<IShellTool>(command == "tar" ? Tar.TryParse(invocation) : Zip.TryParse(invocation));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(new[] { "/alias/..", "/" }, host.PathInfoRequests.Select(path => path.Path));
        Assert.Empty(host.WritableOpenRequests);
        Assert.Empty(host.ResolutionBatches);
        Assert.Empty(host.ClosedDescriptors);
        Assert.Contains("Cannot safely modify", Utf8Text.Decode(Assert.Single(host.Appends).Content));
    }

    [Theory]
    [InlineData("tar -cf dir/../archive input")]
    [InlineData("zip dir/../archive input")]
    public async Task AllowsOutputWhosePreservedAndCanonicalParentsMatch(string script)
    {
        var host = new BasicShellHost(TreeSource.Source(TreeSource.Directory("dir"), TreeSource.File("input", "payload")),
            StandardShellTools.Registry, new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));

        var result = await host.RunAsync(script, CancellationToken.None);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(host.StandardError.TextContent);
        Assert.Equal(FilePathKind.File, await host.GetPathKindAsync(new FilePathLookup(new ShellPath(script.StartsWith("zip ", StringComparison.Ordinal) ? "/archive.zip" : "/archive"), FileLinkFollowing.Follow), CancellationToken.None));
        Assert.Equal("payload", await host.ReadFileAsync(
            new FilePathLookup(new ShellPath("/input"), FileLinkFollowing.Follow), CancellationToken.None));
    }

    [Theory]
    [InlineData("tar -cf dir/../dev/null input", true)]
    [InlineData("zip dir/../dev/null input", true)]
    [InlineData("tar -cf dir/.././dev//null input", true)]
    [InlineData("zip dir/.././dev//null input", true)]
    [InlineData("tar -cf missing/../dev/null input", false)]
    [InlineData("zip missing/../dev/null input", false)]
    [InlineData("tar -cf dir/../dev/null/ input", false)]
    [InlineData("zip dir/../dev/null/ input", false)]
    public async Task NullDeviceAliasesPreserveTraversalWithoutADevDirectory(string script, bool succeeds)
    {
        var host = new BasicShellHost(TreeSource.Source(TreeSource.Directory("dir"), TreeSource.File("input", "payload")),
            StandardShellTools.Registry, new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));

        var result = await host.RunAsync(script, CancellationToken.None);

        Assert.Equal(succeeds ? 0 : 1, result.ExitCode);
        Assert.Equal(succeeds, host.StandardError.TextContent.Length == 0);
        Assert.Empty(host.FileTree.GetDiff().Changes);
    }
}
