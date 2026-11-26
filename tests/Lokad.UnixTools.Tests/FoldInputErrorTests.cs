using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed class FoldInputErrorTests
{
    [Theory]
    [InlineData(false, false, "provider failed\n")]
    [InlineData(false, true, "provider failed\r\n")]
    [InlineData(true, false, "provider failed\n\n")]
    [InlineData(true, true, "provider failed\r \n")]
    public async Task Fold_PreservesReadDetailAndAvailableBytes(bool file, bool reachedEoF, string detail)
    {
        var reads = 0;
        var host = new TestOperationVisitor([]) { RecordAppends = true, BeforeReadBytes = () => reads++ };
        if (file)
        {
            host.EnqueueOpenFileDescriptor(3);
            host.EnqueueCloseDescriptorException(new IOException("secondary close failure"));
        }
        host.EnqueueByteReadResult("abcde"u8.ToArray(), ByteReadResult.Failure(5, new OperationError(detail), reachedEoF));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(1, await Parse(file ? ["./input"] : [], FileDescriptor.StdErr).ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(1, reads);
        Assert.Equal(2, host.Appends.Count);
        Assert.Equal(FileDescriptor.StdOut, host.Appends[0].Descriptor);
        Assert.Equal("abcd\ne"u8.ToArray(), host.Appends[0].Content);
        Assert.Equal(FileDescriptor.StdErr, host.Appends[1].Descriptor);
        Assert.Equal("fold: " + (file ? "./input" : "-") + ": " + detail, Utf8Text.Decode(host.Appends[1].Content));
        Assert.Equal<FileDescriptor>(file ? [new(3)] : [], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, false, true)]
    [InlineData(true, true, true)]
    public async Task Fold_StoppedDiagnosticsOnlyStopLaterInputsWhenMerged(bool merged, bool writeFailure, bool openFailure)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        var error = new OperationError("provider failed\r \n");
        var expectedClosed = new List<FileDescriptor>();
        if (openFailure)
            host.EnqueueFileOpenResult(FileOpenResult.Failed(error));
        else
        {
            host.EnqueueOpenFileDescriptor(3);
            host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.Failure(0, error, reachedEoF: false));
            host.EnqueueCloseDescriptor();
            expectedClosed.Add(new(3));
        }
        host.EnqueueAppendResult(writeFailure ? DescriptorWriteResult.WriteFailure : DescriptorWriteResult.Closed);
        if (!merged)
        {
            host.EnqueueFileOpenResult(FileOpenResult.Failed(error));
            host.EnqueueOpenFileDescriptor(4);
            host.EnqueueByteReadResult("abcde"u8.ToArray(), ByteReadResult.Failure(5, error, reachedEoF: true));
            host.EnqueueCloseDescriptorException(new IOException("secondary close failure"));
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
            expectedClosed.Add(new(4));
        }
        var standardError = merged ? FileDescriptor.StdOut : FileDescriptor.StdErr;

        Assert.Equal(1, await Parse(["./bad", "./also-bad", "./last"], standardError).ExecuteAsync(host, CancellationToken.None));

        var diagnostic = Assert.Single(host.Appends, append => append.Descriptor == standardError);
        Assert.Equal("fold: ./bad: " + error.Message, Utf8Text.Decode(diagnostic.Content));
        if (!merged)
            Assert.Equal("abcd\ne"u8.ToArray(), Assert.Single(host.Appends, append => append.Descriptor == FileDescriptor.StdOut).Content);
        Assert.Equal(expectedClosed, host.ClosedDescriptors);
        Assert.Equal(merged ? 1 : 3, host.ResolutionBatches.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Fold_StoppedMergedOutputSuppressesReadAndWriteDiagnostics(bool writeFailure)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult("abcde"u8.ToArray(), ByteReadResult.Failure(5, new OperationError("provider failed\n"), reachedEoF: false));
        host.EnqueueAppendResult(writeFailure ? DescriptorWriteResult.WriteFailure : DescriptorWriteResult.Closed);
        host.EnqueueCloseDescriptorException(new IOException("secondary close failure"));

        Assert.Equal(1, await Parse(["./input", "./unopened"], FileDescriptor.StdOut).ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("abcd\ne"u8.ToArray(), Assert.Single(host.Appends).Content);
        Assert.Equal<FileDescriptor>([new(3)], host.ClosedDescriptors);
        Assert.Single(host.ResolutionBatches);
    }

    [Fact]
    public async Task Fold_ContinuesWithBorrowedStdinAfterFailedFile()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult("ab"u8.ToArray(), ByteReadResult.Failure(2, new OperationError("provider failed\n"), reachedEoF: true));
        host.EnqueueByteReadResult("cde"u8.ToArray(), ByteReadResult.Success(3, reachedEoF: true));
        host.EnqueueCloseDescriptorException(new IOException("secondary close failure"));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(1, await Parse(["./bad", "-"], FileDescriptor.StdErr).ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(3, host.Appends.Count);
        Assert.Equal("ab"u8.ToArray(), host.Appends[0].Content);
        Assert.Equal("fold: ./bad: provider failed\n", Utf8Text.Decode(host.Appends[1].Content));
        Assert.Equal("cde"u8.ToArray(), host.Appends[2].Content);
        Assert.Equal<FileDescriptor>([new(3)], host.ClosedDescriptors);
    }

    [Fact]
    public async Task Fold_DoesNotReportLaterOutputFailureToStoppedStderr()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueFileOpenResult(FileOpenResult.Failed(new OperationError("Permission denied\n")));
        host.EnqueueByteReadResult("a"u8.ToArray(), ByteReadResult.Success(1, reachedEoF: true));
        host.EnqueueAppendResult(DescriptorWriteResult.Closed);
        host.EnqueueAppendResult(DescriptorWriteResult.WriteFailure);

        Assert.Equal(1, await Parse(["./bad", "-"], FileDescriptor.StdErr).ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(2, host.Appends.Count);
        Assert.Equal(FileDescriptor.StdErr, host.Appends[0].Descriptor);
        Assert.Equal(FileDescriptor.StdOut, host.Appends[1].Descriptor);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Fold_ReportingExceptionOrCancellationFollowsCleanup(bool canceled)
    {
        using var cancellation = new CancellationTokenSource();
        var host = new TestOperationVisitor([]);
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.ReadFailure);
        host.EnqueueCloseDescriptorException(new IOException("secondary close failure"));
        Exception original = canceled ? new OperationCanceledException(cancellation.Token) : new IOException("diagnostic failed");
        host.BeforeAppend = (_, _) =>
        {
            Assert.Equal<FileDescriptor>([new(3)], host.ClosedDescriptors);
            if (canceled)
                cancellation.Cancel();
            throw original;
        };

        Assert.Same(original, await Record.ExceptionAsync(() =>
            Parse(["./input"], FileDescriptor.StdErr).ExecuteAsync(host, cancellation.Token)));
    }

    private static Fold Parse(string[] files, FileDescriptor standardError) =>
        Assert.IsType<Fold>(Fold.TryParse(new CommandInvocation("fold",
            [ShellValue.FromText("-w4"), .. files.Select(ShellValue.FromText)], ShellPath.Root, [],
            FileDescriptor.StdIn, FileDescriptor.StdOut, standardError)));
}
