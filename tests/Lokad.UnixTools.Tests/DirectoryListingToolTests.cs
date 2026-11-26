using Lokad.UnixTools.Hosting.Commands;
using Lokad.ContentAddr.Memory;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;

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
        var basic = new BasicShellHost(TreeSource.Empty(), StandardShellTools.Registry,
            new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        var invocation = new CommandInvocation(command,
            arguments.Split(' ').Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
        Assert.True(StandardShellTools.Registry.TryCreateTool(basic, invocation, out var tool));
        Assert.NotNull(tool);

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.NotEqual(0, exitCode);
        Assert.Equal($"{command}: /dir: Not a directory\n", fileSystem.GetOutput(FileDescriptor.StdErr));
    }
}
