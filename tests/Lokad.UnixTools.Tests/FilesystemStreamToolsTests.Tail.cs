using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed partial class FilesystemStreamToolsTests
{
    [Theory]
    [InlineData("tail")]
    public async Task RecordTools_ReportTailInputReadError(string command)
    {
        var invocation = new CommandInvocation(command, [], currentDirectory: ShellPath.Root, [],
            FileDescriptor.StdIn, FileDescriptor.StdOut, FileDescriptor.StdErr);
        var tool = Tail.TryParse(invocation);
        Assert.NotNull(tool);
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.Failure(0, error: new OperationError("read error\n"), reachedEoF: false));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(1, exitCode);
        var error = Assert.Single(host.Appends, append => append.Descriptor == FileDescriptor.StdErr);
        Assert.EndsWith("read error\n", Utf8Text.Decode(error.Content), StringComparison.OrdinalIgnoreCase);
    }
}
