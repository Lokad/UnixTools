using System.IO;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed partial class TailTests
{
    [Theory]
    [InlineData("-n", "1", false, false, "last")]
    [InlineData("-c", "2", false, true, "st")]
    [InlineData("-n", "+2", false, true, "last")]
    [InlineData("-c", "+3", false, false, "last")]
    [InlineData("-n", "1", true, true, "last")]
    [InlineData("-c", "2", true, false, "st")]
    [InlineData("-n", "+2", true, false, "last")]
    [InlineData("-c", "+3", true, true, "last")]
    public async Task Tail_PreservesFailedReadBytesAndReportsInput(
        string option, string count, bool file, bool final, string expected)
    {
        const string detail = "provider detail\r \n\n";
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult("a\nlast"u8.ToArray(), ByteReadResult.Failure(6, new OperationError(detail), final));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        if (file)
        {
            host.EnqueueOpenFileDescriptor(9);
            host.EnqueueCloseDescriptor();
        }
        var errorDescriptor = new FileDescriptor(42);
        var tool = Assert.IsType<Tail>(Tail.TryParse(new CommandInvocation("tail",
            ((string[])(file ? [option, count, "./input"] : [option, count])).Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [],
            FileDescriptor.StdIn, FileDescriptor.StdOut, errorDescriptor)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(2, host.Appends.Count);
        Assert.Equal(FileDescriptor.StdOut, host.Appends[0].Descriptor);
        Assert.Equal(expected, Utf8Text.Decode(host.Appends[0].Content));
        Assert.Equal(errorDescriptor, host.Appends[1].Descriptor);
        Assert.Equal((file ? "tail: ./input: " : "tail: ") + detail,
            Utf8Text.Decode(host.Appends[1].Content));
        Assert.Equal<FileDescriptor>(file ? [new(9)] : [], host.ClosedDescriptors);
    }

    [Fact]
    public async Task Tail_ContinuesAfterReadAndCleanupFailure()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(9);
        host.EnqueueOpenFileDescriptor(10);
        host.EnqueueByteReadResult("a\nbad"u8.ToArray(), ByteReadResult.Failure(5, new OperationError("provider failed\n"), reachedEoF: false));
        host.EnqueueByteReadResult("good\n"u8.ToArray(), ByteReadResult.Success(5, reachedEoF: true));
        foreach (var status in new[] { 0, 0, 9, 0, 0 })
            host.EnqueueAppendResult(status == 0 ? DescriptorWriteResult.Open : DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        host.EnqueueCloseDescriptorTask(Task.FromException(new IOException("cleanup")));
        host.EnqueueCloseDescriptorException(new IOException("later cleanup"));
        var tool = Assert.IsType<Tail>(Tail.TryParse(BuildInvocation("tail", "-n", "1", "./bad", "./good")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("==> ./bad <==\nbad\n==> ./good <==\ngood\n", Utf8Text.Decode(host.Appends
            .Where(append => append.Descriptor == FileDescriptor.StdOut)
            .SelectMany(append => append.Content).ToArray()));
        Assert.Equal("tail: ./bad: provider failed\n",
            Utf8Text.Decode(Assert.Single(host.Appends, append => append.Descriptor == FileDescriptor.StdErr).Content));
        Assert.Equal<FileDescriptor>([new(9), new(10)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("Permission denied\n")]
    [InlineData("provider detail\r \n\n")]
    public async Task Tail_PreservesOpenFailureAndHeaderOrder(string detail)
    {
        var host = new MockFileSystem();
        host.AddFile("/first", "a\nb");
        host.AddReadOpenError("/blocked", detail);
        host.AddFile("/last", "c\nd\n");
        var tool = Assert.IsType<Tail>(Tail.TryParse(BuildInvocation("tail", "-n", "1", "./first", "./blocked", "./last")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("==> ./first <==\nb\n==> ./last <==\nd\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("tail: ./blocked: " + detail, host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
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
    public async Task Tail_StoppedDiagnosticsOnlyStopLaterHeadersAndInputsWhenMerged(bool merged, bool writeFailure, bool openFailure)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        var error = new OperationError("provider failed\n");
        var expectedClosed = new List<FileDescriptor>();
        if (openFailure)
            host.EnqueueFileOpenResult(FileOpenResult.Failed(error));
        else
        {
            host.EnqueueAppendResult(DescriptorWriteResult.Open); // First successful header.
            host.EnqueueOpenFileDescriptor(3);
            host.EnqueueByteReadResult("a\npartial"u8.ToArray(), ByteReadResult.Failure(9, error, reachedEoF: false));
            host.EnqueueCloseDescriptor();
            host.EnqueueAppendResult(DescriptorWriteResult.Open); // Selected bytes precede the diagnostic.
            expectedClosed.Add(new(3));
        }
        host.EnqueueAppendResult(writeFailure ? DescriptorWriteResult.WriteFailure : DescriptorWriteResult.Closed);
        if (!merged)
        {
            host.EnqueueFileOpenResult(FileOpenResult.Failed(error));
            host.EnqueueOpenFileDescriptor(4);
            host.EnqueueByteReadResult("good\n"u8.ToArray(), ByteReadResult.Failure(5, error, reachedEoF: true));
            host.EnqueueCloseDescriptor();
            for (var index = 0; index < 2; index++) // Header and the last input's bytes.
                host.EnqueueAppendResult(DescriptorWriteResult.Open);
            expectedClosed.Add(new(4));
        }
        var standardError = merged ? FileDescriptor.StdOut : FileDescriptor.StdErr;
        var tool = ParseInputFailureTool(["./bad", "./also-bad", "./last"], standardError);

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        var firstOutput = openFailure ? "" : "==> ./bad <==\npartial";
        const string diagnostic = "tail: ./bad: provider failed\n";
        Assert.Equal(merged ? firstOutput + diagnostic : firstOutput + (openFailure ? "" : "\n") + "==> ./last <==\ngood\n",
            InputFailureOutput(host, FileDescriptor.StdOut));
        if (!merged)
            Assert.Equal(diagnostic, InputFailureOutput(host, standardError));
        Assert.Equal(expectedClosed, host.ClosedDescriptors);
        Assert.Equal(merged ? 1 : 3, host.ResolutionBatches.Count);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Tail_StoppedStdoutOnlySuppressesMergedReadDiagnostic(bool merged, bool writeFailure)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult("a\npartial"u8.ToArray(),
            ByteReadResult.Failure(9, new OperationError("provider failed\n"), reachedEoF: false));
        host.EnqueueCloseDescriptorException(new IOException("cleanup failed"));
        host.EnqueueAppendResult(DescriptorWriteResult.Open); // First input header.
        host.EnqueueAppendResult(writeFailure ? DescriptorWriteResult.WriteFailure : DescriptorWriteResult.Closed);
        if (!merged)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var standardError = merged ? FileDescriptor.StdOut : FileDescriptor.StdErr;
        var tool = Assert.IsType<Tail>(Tail.TryParse(new CommandInvocation("tail",
            [ShellValue.FromText("-n"), ShellValue.FromText("+1"), ShellValue.FromText("./input"), ShellValue.FromText("./unopened")],
            ShellPath.Root, [], FileDescriptor.StdIn, FileDescriptor.StdOut, standardError)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("==> ./input <==\na\npartial", InputFailureOutput(host, FileDescriptor.StdOut));
        if (!merged)
            Assert.Equal("tail: ./input: provider failed\n", InputFailureOutput(host, standardError));
        Assert.Equal(merged ? 2 : 3, host.Appends.Count);
        Assert.Single(host.ResolutionBatches);
        Assert.Equal<FileDescriptor>([new(3)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tail_ReportingExceptionOrCancellationSurvivesCleanup(bool canceled)
    {
        using var cancellation = new CancellationTokenSource();
        var host = new TestOperationVisitor([]);
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.ReadFailure);
        host.EnqueueCloseDescriptorException(new IOException("cleanup failed"));
        Exception original = canceled ? new OperationCanceledException(cancellation.Token) : new IOException("diagnostic failed");
        host.BeforeAppend = (_, _) =>
        {
            if (canceled)
                cancellation.Cancel();
            throw original;
        };

        Assert.Same(original, await Record.ExceptionAsync(() =>
            ParseInputFailureTool(["./input"], FileDescriptor.StdErr).ExecuteAsync(host, cancellation.Token)));
        Assert.Equal<FileDescriptor>([new(3)], host.ClosedDescriptors);
    }

    [Fact]
    public async Task Tail_MemoryLimitAfterStoppedStderrStopsLaterInputs()
    {
        const int chunkBytes = 64 * 1024;
        const int maximumReads = 4;
        var host = new TestOperationVisitor([])
        {
            RecordAppends = true,
            MemoryBudget = new MemoryGovernor(maximumReads * chunkBytes)
        };
        host.EnqueueFileOpenResult(FileOpenResult.Failed(new OperationError("provider failed\n")));
        host.EnqueueOpenFileDescriptor(3);
        var chunk = new byte[chunkBytes];
        chunk.AsSpan().Fill((byte)'x');
        var retainedReads = 0;
        host.BeforeDescriptorRead = descriptor =>
        {
            Assert.Equal(new FileDescriptor(3), descriptor);
            Assert.InRange(++retainedReads, 1, maximumReads);
            host.EnqueueByteReadResult(chunk, ByteReadResult.Success(chunk.Length, reachedEoF: false));
        };
        host.EnqueueCloseDescriptorException(new IOException("cleanup failed"));
        host.EnqueueAppendResult(DescriptorWriteResult.Closed); // Open diagnostic.
        host.EnqueueAppendResult(DescriptorWriteResult.Open); // First successful header.

        Assert.Equal(1, await ParseInputFailureTool(["./bad", "./large", "./last"], FileDescriptor.StdErr)
            .ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("==> ./large <==\n", InputFailureOutput(host, FileDescriptor.StdOut));
        Assert.Equal("tail: ./bad: provider failed\n", InputFailureOutput(host, FileDescriptor.StdErr));
        Assert.InRange(retainedReads, 1, maximumReads);
        Assert.Equal(2, host.ResolutionBatches.Count);
        Assert.Equal<FileDescriptor>([new(3)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tail_CleanupDoesNotReplaceReadExceptionOrCancellation(bool canceled)
    {
        Exception failure = canceled
            ? new OperationCanceledException(new CancellationToken(canceled: true))
            : new IOException("read");
        var host = new TestOperationVisitor([]) { BeforeReadBytes = () => throw failure };
        host.EnqueueOpenFileDescriptor(9);
        host.EnqueueCloseDescriptorTask(Task.FromException(new IOException("cleanup")));
        var tool = Assert.IsType<Tail>(Tail.TryParse(BuildInvocation("tail", "input")));

        var actual = await Assert.ThrowsAnyAsync<Exception>(() => tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Same(failure, actual);
        Assert.Equal<FileDescriptor>([new(9)], host.ClosedDescriptors);
    }

    [Fact]
    public async Task Tail_DoesNotHideCleanupFailureAfterSuccessfulRead()
    {
        var host = new TestOperationVisitor([]);
        host.EnqueueOpenFileDescriptor(9);
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.EndOfFile);
        var failure = new IOException("cleanup");
        host.EnqueueCloseDescriptorTask(Task.FromException(failure));
        var tool = Assert.IsType<Tail>(Tail.TryParse(BuildInvocation("tail", "input")));

        var actual = await Assert.ThrowsAsync<IOException>(() => tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Same(failure, actual);
        Assert.Equal<FileDescriptor>([new(9)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("-n")]
    [InlineData("-c")]
    public async Task Tail_ZeroCountDoesNotReadOrCloseBorrowedInput(string option)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        var tool = Assert.IsType<Tail>(Tail.TryParse(BuildInvocation("tail", option, "0")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.Appends);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("-n1 -n0 missing")]
    [InlineData("-n0 a b")]
    [InlineData("-v -c0 a")]
    [InlineData("-v --lines=0 - a")]
    [InlineData("-n3 --bytes=0 missing")]
    public async Task Tail_ZeroSuffixSkipsOpensAndHeaders(string arguments)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        var tool = Assert.IsType<Tail>(Tail.TryParse(BuildInvocation("tail", arguments.Split(' '))));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.Appends);
        Assert.Empty(host.ClosedDescriptors);
        Assert.Empty(host.ResolutionBatches);
    }

    [Theory]
    [InlineData("-n0 -n1", "b\n")]
    [InlineData("-n+0", "a\nb\n")]
    [InlineData("-c+0", "a\nb\n")]
    public async Task Tail_ZeroOriginAndReplacedZeroCountsStillReadFiles(string options, string output)
    {
        var host = new MockFileSystem();
        host.AddFile("/input", "a\nb\n");
        var tool = Assert.IsType<Tail>(Tail.TryParse(BuildInvocation("tail", [..options.Split(' '), "input"])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tail_PreservesOutputFailureWhenCleanupAlsoFails(bool readFails)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(9);
        host.EnqueueByteReadResult("line\n"u8.ToArray(), readFails
            ? ByteReadResult.Failure(5, error: new OperationError("read error\n"), reachedEoF: true)
            : ByteReadResult.Success(5, reachedEoF: true));
        host.EnqueueAppendResult(DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        if (readFails)
            host.EnqueueAppendResult(DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        host.EnqueueCloseDescriptorTask(Task.FromException(new IOException("cleanup")));
        var tool = Assert.IsType<Tail>(Tail.TryParse(BuildInvocation("tail", "input")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(readFails ? 2 : 1, host.Appends.Count);
        Assert.Equal<FileDescriptor>([new(9)], host.ClosedDescriptors);
    }

    private static Tail ParseInputFailureTool(string[] files, FileDescriptor standardError) =>
        Assert.IsType<Tail>(Tail.TryParse(new CommandInvocation("tail",
            [ShellValue.FromText("-n"), ShellValue.FromText("1"), .. files.Select(ShellValue.FromText)],
            ShellPath.Root, [], FileDescriptor.StdIn, FileDescriptor.StdOut, standardError)));

    private static string InputFailureOutput(TestOperationVisitor host, FileDescriptor descriptor) =>
        Utf8Text.Decode(host.Appends.Where(append => append.Descriptor == descriptor)
            .SelectMany(append => append.Content).ToArray());
}
