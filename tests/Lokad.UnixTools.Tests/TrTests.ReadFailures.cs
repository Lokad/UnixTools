using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed partial class TrTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Tr_OutputClosureStopsReadingWithoutLosingAnObservedReadFailure(bool failedInput, bool mergedOutput)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult("a"u8.ToArray(), failedInput
            ? ByteReadResult.Failure(1, error: new OperationError("read error\n"), reachedEoF: false)
            : ByteReadResult.Success(1, reachedEoF: false));
        host.EnqueueAppendResult(DescriptorWriteResult.Closed);
        var writesDiagnostic = failedInput && !mergedOutput;
        if (writesDiagnostic)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Tr>(Tr.TryParse(new CommandInvocation(
            "tr", [ShellValue.FromText("a"), ShellValue.FromText("b")], ShellPath.Root, [],
            FileDescriptor.StdIn, FileDescriptor.StdOut, mergedOutput ? FileDescriptor.StdOut : FileDescriptor.StdErr)));

        Assert.Equal(failedInput ? 1 : 0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(writesDiagnostic ? 2 : 1, host.Appends.Count);
        Assert.Equal(FileDescriptor.StdOut, host.Appends[0].Descriptor);
        Assert.Equal("b"u8.ToArray(), host.Appends[0].Content);
        if (writesDiagnostic)
        {
            Assert.Equal(FileDescriptor.StdErr, host.Appends[1].Descriptor);
            Assert.Equal("tr: read error\n"u8.ToArray(), host.Appends[1].Content);
        }
        Assert.Empty(host.ClosedDescriptors);
    }

    [Fact]
    public async Task Tr_StopsBeforeReadingWhenWarningOutputCloses()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueAppendResult(DescriptorWriteResult.Closed);
        var tool = Assert.IsType<Tr>(Tr.TryParse(new CommandInvocation("tr", [ShellValue.FromText("\\"), ShellValue.FromText("x")],
            ShellPath.Root, [], FileDescriptor.StdIn, FileDescriptor.StdErr, FileDescriptor.StdErr)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(FileDescriptor.StdErr, Assert.Single(host.Appends).Descriptor);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Tr_TransformsFailedPayloadBeforeRedirectedDiagnostic(bool reachedEof, bool knownCause)
    {
        var input = new FileDescriptor(11);
        var output = new FileDescriptor(12);
        var error = new FileDescriptor(13);
        var tool = Assert.IsType<Tr>(Tr.TryParse(new CommandInvocation("tr", [ShellValue.FromText("a"), ShellValue.FromText("b")], ShellPath.Root, [], input, output, error)));
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult(new byte[] { (byte)'a', 0, 0xff, 13, 10 },
            ByteReadResult.Failure(5, knownCause ? OperationError.BadFileDescriptor : new OperationError("read error\n"), reachedEof));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        var reads = 0;
        host.BeforeReadBytes = () => reads++;

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(1, reads);
        Assert.Equal(2, host.Appends.Count);
        Assert.Equal(output, host.Appends[0].Descriptor);
        Assert.Equal(new byte[] { (byte)'b', 0, 0xff, 13, 10 }, host.Appends[0].Content);
        Assert.Equal(error, host.Appends[1].Descriptor);
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(knownCause ? "tr: Bad file descriptor\n" : "tr: read error\n"), host.Appends[1].Content);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tr_SqueezesAcrossBatchesBeforeReadFailure(bool mergedOutput)
    {
        var tool = Assert.IsType<Tr>(Tr.TryParse(new CommandInvocation("tr", [ShellValue.FromText("-s"), ShellValue.FromText("a"), ShellValue.FromText("b")], ShellPath.Root, [],
            FileDescriptor.StdIn, FileDescriptor.StdOut, mergedOutput ? FileDescriptor.StdOut : FileDescriptor.StdErr)));
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueReadResult(ReadResult.Success("aa"u8.ToArray(), [], reachedEoF: false));
        host.EnqueueByteReadResult("aab"u8.ToArray(), ByteReadResult.Failure(3, error: new OperationError("read error\n"), reachedEoF: false));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(2, host.Appends.Count);
        Assert.Equal(FileDescriptor.StdOut, host.Appends[0].Descriptor);
        Assert.Equal("b"u8.ToArray(), host.Appends[0].Content);
        Assert.Equal(mergedOutput ? FileDescriptor.StdOut : FileDescriptor.StdErr, host.Appends[1].Descriptor);
        Assert.Equal("tr: read error\n"u8.ToArray(), host.Appends[1].Content);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tr_OutputFailureStopsBeforeAnotherReadOrDiagnostic(bool failedInput)
    {
        var tool = Assert.IsType<Tr>(Tr.TryParse(BuildInvocation("tr", "a", "b")));
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult("a"u8.ToArray(), failedInput
            ? ByteReadResult.Failure(1, error: new OperationError("read error\n"), reachedEoF: false)
            : ByteReadResult.Success(1, reachedEoF: false));
        host.EnqueueAppendResult(DescriptorWriteResult.Failure(new OperationError("Write failed\n")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        var output = Assert.Single(host.Appends);
        Assert.Equal(FileDescriptor.StdOut, output.Descriptor);
        Assert.Equal("b"u8.ToArray(), output.Content);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("--version")]
    public async Task Tr_SpecialOutputFailureDoesNotReadOrCloseInput(string option)
    {
        var tool = Assert.IsType<Tr>(Tr.TryParse(BuildInvocation("tr", option)));
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueAppendResult(DescriptorWriteResult.Failure(new OperationError("Write failed\n")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(FileDescriptor.StdOut, Assert.Single(host.Appends).Descriptor);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Fact]
    public async Task Tr_ReportsFailureEvenWhenAllFailedBytesAreDeleted()
    {
        var tool = Assert.IsType<Tr>(Tr.TryParse(BuildInvocation("tr", "-d", "a")));
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult("aaa"u8.ToArray(), ByteReadResult.Failure(3, error: new OperationError("read error\n"), reachedEoF: true));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        var error = Assert.Single(host.Appends);
        Assert.Equal(FileDescriptor.StdErr, error.Descriptor);
        Assert.Equal("tr: read error\n"u8.ToArray(), error.Content);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tr_DoesNotReplaceReadExceptionOrCancellation(bool canceled)
    {
        var tool = Assert.IsType<Tr>(Tr.TryParse(BuildInvocation("tr", "a", "b")));
        Exception original = canceled ? new OperationCanceledException() : new InvalidOperationException("read failed");
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueReadTask(Task.FromException<ReadResult>(original));

        Assert.Same(original, await Record.ExceptionAsync(() => tool.ExecuteAsync(host, CancellationToken.None)));
        Assert.Empty(host.Appends);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TrPreservesFinalBytesAndReportsFailureAfterPartialOutput(bool failAfterData)
    {
        var invocation = new CommandInvocation("tr", [ShellValue.FromText("a"), ShellValue.FromText("b")], ShellPath.Root, [],
            FileDescriptor.StdIn, FileDescriptor.StdOut, FileDescriptor.StdErr);
        var tool = Assert.IsType<Tr>(Tr.TryParse(invocation));
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueReadResult(ReadResult.Success(new byte[] { (byte)'a', 0xff }, [], reachedEoF: !failAfterData));
        if (failAfterData)
            host.EnqueueReadResult(ReadResult.Failure(error: new OperationError("read error\n")));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        if (failAfterData)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var reads = 0;
        host.BeforeReadBytes = () => reads++;

        Assert.Equal(failAfterData ? 1 : 0, await tool.ExecuteAsync(host, CancellationToken.None));

        var output = Assert.Single(host.Appends, append => append.Descriptor == FileDescriptor.StdOut);
        Assert.Equal(new byte[] { (byte)'b', 0xff }, output.Content);
        Assert.Equal(failAfterData ? 2 : 1, reads);
        Assert.Equal(failAfterData ? 2 : 1, host.Appends.Count);
        if (failAfterData)
        {
            Assert.Equal(FileDescriptor.StdErr, host.Appends[1].Descriptor);
            Assert.Equal("tr: read error\n"u8.ToArray(), host.Appends[1].Content);
        }
        Assert.Empty(host.ClosedDescriptors);
    }
}
