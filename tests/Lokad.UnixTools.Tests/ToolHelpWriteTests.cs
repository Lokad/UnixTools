using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class ToolHelpWriteTests
{
    [Theory]
    [InlineData("sort", "--help", 2)]
    [InlineData("cut", "--help", 1)]
    [InlineData("cut", "--version", 1)]
    public async Task InformationalOutputDistinguishesFailedWritesFromClosedPipes(string command, string flag, int failure)
    {
        var invocation = new CommandInvocation(command, [ShellValue.FromText(flag)], ShellPath.Root, [], null, null, null);
        var tool = Assert.IsType<TextToolHelp>(command == "cut" ? Cut.TryParse(invocation) : Sort.TryParse(invocation));
        foreach (var outcome in new[] { DescriptorWriteResult.Closed, DescriptorWriteResult.WriteFailure })
        {
            var host = new TestOperationVisitor([]) { RecordAppends = true };
            host.EnqueueAppendResult(outcome);
            Assert.Equal(outcome.IsError ? failure : 0, await tool.ExecuteAsync(host, CancellationToken.None));
            var write = Assert.Single(host.Appends);
            Assert.Equal(FileDescriptor.StdOut, write.Descriptor);
            Assert.NotEmpty(write.Content);
        }
    }
}
