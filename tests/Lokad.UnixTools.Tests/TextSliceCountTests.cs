using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed class TextSliceCountTests
{
    [Theory]
    [InlineData("head", 6, 2)]
    [InlineData("tail", 6, 2)]
    [InlineData("head", 7, 0)]
    [InlineData("tail", 7, 0)]
    public async Task CompactCountsChargeReconstruction(string command, int availableCharacters, int expectedExitCode)
    {
        var invocation = new CommandInvocation(command, [ShellValue.FromText("-0007")], currentDirectory: ShellPath.Root, [], null, null, null);
        // Decoding "007" costs three characters; reconstructing "0007" costs four more.
        Assert.True(invocation.TryChargeArgumentCopies(16 * 1024 * 1024 - availableCharacters, out _));
        var host = new MockFileSystem();
        host.SetStandardInput("line\n");
        var tool = Assert.IsAssignableFrom<IShellTool>(Head.TryParse(invocation) ?? Tail.TryParse(invocation));

        Assert.Equal(expectedExitCode, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expectedExitCode == 0 ? "line\n" : "", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(expectedExitCode == 0 ? "" : "shell: word expansion exceeds its word or character limit\n",
            host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(expectedExitCode != 0, invocation.ArgumentCopyLimitExceeded);
    }
}
