using System.Text;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed partial class HeadTests
{
    [Theory]
    [InlineData(2, false, false)]
    [InlineData(2, false, true)]
    [InlineData(2, true, false)]
    [InlineData(2, true, true)]
    [InlineData(3, true, true)]
    public async Task Head_BufferedLineFailureIsReportedAtAndBeforeTheLimit(
        int count, bool final, bool knownCause)
    {
        var reads = 0;
        var host = new TestOperationVisitor([]) { RecordAppends = true, BeforeReadBytes = () => reads++ };
        host.EnqueueByteReadResult("first\nsecond\n"u8.ToArray(),
            ByteReadResult.Failure(13,
                knownCause ? new OperationError("Input/output error\n") : new OperationError("read error\n"), final));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        var tool = Assert.IsType<Head>(Head.TryParse(BuildInvocation("head", "-n" + count)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal<FileDescriptor>([FileDescriptor.StdOut, FileDescriptor.StdErr],
            host.Appends.Select(append => append.Descriptor));
        Assert.Equal("first\nsecond\n"u8.ToArray(), host.Appends[0].Content);
        Assert.Equal(knownCause ? "head: error reading 'standard input': Input/output error\n"
                : "head: error reading 'standard input': read error\n",
            Encoding.UTF8.GetString(host.Appends[1].Content));
        Assert.Equal(1, reads);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Fact]
    public async Task Head_BufferedFailureSurvivesOwnedCleanupAndContinuesInputs()
    {
        var reads = 0;
        var host = new TestOperationVisitor([]) { RecordAppends = true, BeforeReadBytes = () => reads++ };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueOpenFileDescriptor(4);
        host.EnqueueByteReadResult("first\n"u8.ToArray(),
            ByteReadResult.Failure(6, new OperationError("Input/output error\n"), reachedEoF: false));
        host.EnqueueReadResult(ReadResult.Success("second\n"u8.ToArray(), [], reachedEoF: true));
        host.EnqueueCloseDescriptorException(new IOException("close failed"));
        host.EnqueueCloseDescriptorException(new IOException("close failed"));
        host.EnqueueCloseDescriptor();
        for (var index = 0; index < 5; index++)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Head>(Head.TryParse(BuildInvocation("head", "-n1", "bad", "good")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal<FileDescriptor>(
            [FileDescriptor.StdOut, FileDescriptor.StdOut, FileDescriptor.StdErr, FileDescriptor.StdOut, FileDescriptor.StdOut],
            host.Appends.Select(append => append.Descriptor));
        Assert.Equal("==> bad <==\nfirst\n\n==> good <==\nsecond\n",
            Encoding.UTF8.GetString(host.Appends.Where(append => append.Descriptor == FileDescriptor.StdOut)
                .SelectMany(append => append.Content).ToArray()));
        Assert.Equal("head: error reading 'bad': Input/output error\n",
            Encoding.UTF8.GetString(host.Appends[2].Content));
        Assert.Equal(2, reads);
        Assert.Equal<FileDescriptor>([new(3), new(4)], host.ClosedDescriptors);
    }
}
