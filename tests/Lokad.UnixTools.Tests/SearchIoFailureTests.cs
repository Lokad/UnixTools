using System.Text;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Exceptions;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class SearchIoFailureTests
{

    [Theory]
    [InlineData("grep x ./input", 2)]
    [InlineData("rg x ./input", 2)]
    public async Task CommandsReportExpectedInputCloseFailures(string command, int status)
    {
        var files = new MockFileSystem();
        files.AddFile("/input", "x\n");
        var host = new TestOperationVisitor([]) { FileHost = files, RecordAppends = true };
        host.EnqueueCloseDescriptorResult(Cause);
        for (var i = 0; i < 20; i++)
        {
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
            host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File,
                new FileMetadata(2, default, FileAccessRights.Read, null, null, null, null, null)));
        }

        Assert.Equal(status, await Parse(command, FileDescriptor.StdErr).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(command.Split(' ')[0] + ": ./input: " + Cause.Message, Output(host, FileDescriptor.StdErr));
    }

    private static readonly OperationError Cause = new("provider: denied \r\n\n")
        { Kind = OperationErrorKind.PermissionDenied };

    [Theory]
    [InlineData("grep x /missing /unvisited")]
    [InlineData("rg x /missing /unvisited")]
    public async Task MergedSearchDiagnosticStopsBeforeOpeningLaterInputs(string command)
    {
        var host = new MockFileSystem { AppendRemainsOpen = false };
        host.AddFile("/unvisited", "x\n");
        var reads = 0;
        host.BeforeRead = () => reads++;

        Assert.Equal(2, await Parse(command, FileDescriptor.StdOut).ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("/missing:", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, reads);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task GrepDoesNotRetryClosedDiagnostics()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        for (var i = 0; i < 2; i++)
        {
            host.EnqueueOpenFileDescriptor(4 + i);
            host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.Failure(0, Cause, true));
            host.EnqueueCloseDescriptor();
            host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, default));
            host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, default));
        }
        host.EnqueueAppendResult(DescriptorWriteResult.Closed);

        Assert.Equal(2, await Parse("grep x /first /second", FileDescriptor.StdErr).ExecuteAsync(host, CancellationToken.None));
        Assert.Single(host.Appends);
        Assert.Equal(2, host.ClosedDescriptors.Count);
    }

    private static IShellTool Parse(string text, FileDescriptor standardError)
    {
        var words = text.Split(' ');
        var invocation = new CommandInvocation(words[0], words[1..].Select(ShellValue.FromText).ToArray(),
            ShellPath.Root, [], FileDescriptor.StdIn, FileDescriptor.StdOut, standardError);
        return UnixToolRegistry.CreateAll(SearchTestTools.Options).Factories[words[0]](invocation);
    }

    private static string Output(TestOperationVisitor host, FileDescriptor descriptor) =>
        Encoding.UTF8.GetString(host.Appends.Where(append => append.Descriptor == descriptor)
            .SelectMany(append => append.Content).ToArray());
}
