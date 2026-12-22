using System.Text;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class SedReadErrorTests
{
    [Theory]
    [InlineData("-i.bak y/A/X/ d a b", 4, false, false, false)]
    [InlineData("-i.bak y/A/X/ a d b", 4, true, false, true)]
    [InlineData("-i.bak y/A/X/ a b d", 4, true, true, true)]
    [InlineData("-i.bak y/A/X/ a missing b", 2, true, true, true)]
    [InlineData("-i.bak -i y/A/X/ a d b", 4, true, false, false)]
    [InlineData("-i -i.bak y/A/X/ a d b", 4, true, false, true)]
    public async Task DirectoryStopsEditsWhileMissingInputsAllowLaterEdits(
        string arguments, int status, bool editedA, bool editedB, bool backup)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "A\n");
        host.AddFile("/b", "AB\n");
        host.AddDirectory("/d");
        var factory = UnixToolRegistry.CreateAll(UnixToolOptions.Default).Factories["sed"];
        var tool = factory(Invocation(arguments.Split(' ')));
        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(editedA ? "X\n" : "A\n", host.ReadFile("/a"));
        Assert.Equal(editedB ? "XB\n" : "AB\n", host.ReadFile("/b"));
        Assert.Equal(backup && editedA, host.FileExists("/a.bak"));
        Assert.Equal(backup && editedB, host.FileExists("/b.bak"));
        if (backup && editedA)
            Assert.Equal("A\n", host.ReadFile("/a.bak"));
        if (backup && editedB)
            Assert.Equal("AB\n", host.ReadFile("/b.bak"));
        Assert.False(host.FileExists("/a.sed-tmp"));
        Assert.False(host.FileExists("/b.sed-tmp"));
        Assert.Contains(status == 4 ? "d: Is a directory" : "missing: No such file", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-n p a d b", 4, "A\n")]
    [InlineData("-ns p a d b", 4, "A\n")]
    [InlineData("-n 2N;p a d b", 4, "A\n")]
    [InlineData("-n N;p a d b", 0, "A\nB\n")]
    [InlineData("-n $p a d b", 0, "B\n")]
    [InlineData("-n $p d a b", 4, "")]
    [InlineData("-n $p a d", 0, "A\n")]
    public async Task OnlyLookaheadSkipsDirectories(string arguments, int status, string stdout)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "A\n");
        host.AddFile("/b", "B\n");
        host.AddDirectory("/d");
        Assert.Equal(status, await Tool(arguments.Split(' ')).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(stdout, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(status == 4, host.GetOutput(FileDescriptor.StdErr).Length > 0);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("", "x")]
    [InlineData("z\n", "xz\nz\n")]
    public async Task MultilineLookaheadDoesNotTurnAFailedFileIntoSuccessfulEof(string following, string expected)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueOpenFileDescriptor(4);
        host.EnqueueByteReadResult("x"u8.ToArray(), ByteReadResult.Failure(1, new OperationError("read error\n"), false));
        host.EnqueueByteReadResult(Encoding.UTF8.GetBytes(following), following.Length == 0
            ? ByteReadResult.EndOfFile : ByteReadResult.Success(following.Length, reachedEoF: true));
        host.EnqueueCloseDescriptor();
        host.EnqueueCloseDescriptor();
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(1, await Tool("/never/N;$p", "/first", "/next").ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(expected, Output(host, FileDescriptor.StdOut));
        Assert.Equal("sed: /first: read error\n", Output(host, FileDescriptor.StdErr));
        Assert.Equal<FileDescriptor>([new(3), new(4)], host.ClosedDescriptors);
    }

    [Fact]
    public async Task MultilineInputReportsAnEarlierFileReadFailureOnce()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueOpenFileDescriptor(4);
        host.EnqueueByteReadResult("x\n"u8.ToArray(), ByteReadResult.Failure(2, new OperationError("read error\n"), false));
        host.EnqueueByteReadResult("y\n"u8.ToArray(), ByteReadResult.Success(2, reachedEoF: true));
        host.EnqueueCloseDescriptor();
        host.EnqueueCloseDescriptor();
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(1, await Tool(@"N;s/\n/:/", "/first", "/next").ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("x:y\n", Output(host, FileDescriptor.StdOut));
        Assert.Equal("sed: /first: read error\n", Output(host, FileDescriptor.StdErr));
        Assert.Equal<FileDescriptor>([new(3), new(4)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("s/x/y/g", "y\nyy", false)]
    [InlineData("s/x/y/g", "y\nyy", true)]
    [InlineData("$s/x/y/g", "x\nxx", false)]
    [InlineData("$s/x/y/g", "x\nxx", true)]
    [InlineData("q7", "x\n", false)]
    [InlineData("q7", "x\n", true)]
    [InlineData("Q7", "", false)]
    [InlineData("Q7", "", true)]
    [InlineData("N;$p", "x\nxx", false)]
    [InlineData("N;$p", "x\nxx", true)]
    public async Task FailedBatchRetainsOutputWithoutBecomingSuccessfulEof(string script, string expected, bool final)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult("x\nxx"u8.ToArray(), ByteReadResult.Failure(4, new OperationError("read error\n"), final));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        if (expected.Length > 0)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(1, await Tool(script).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, Output(host, FileDescriptor.StdOut));
        Assert.Equal("sed: read error\n", Output(host, FileDescriptor.StdErr));
        Assert.Empty(host.ClosedDescriptors);
    }

    [Fact]
    public async Task LookaheadFailurePreservesTheCurrentLineAndBufferedOutput()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult("x\nx\n"u8.ToArray(), ByteReadResult.Success(4, reachedEoF: false));
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.ReadFailure);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(1, await Tool("s/x/y/").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("y\ny\n", Output(host, FileDescriptor.StdOut));
        Assert.Equal("sed: Bad file descriptor\n", Output(host, FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedUnterminatedInputContinuesWithoutInventingASeparator(bool closeThrows)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueOpenFileDescriptor(4);
        host.EnqueueByteReadResult("x"u8.ToArray(), ByteReadResult.Failure(1, new OperationError("read error\n"), false));
        host.EnqueueByteReadResult("z\n"u8.ToArray(), ByteReadResult.Success(2, reachedEoF: true));
        if (closeThrows)
            host.EnqueueCloseDescriptorException(new IOException("first cleanup"));
        else
            host.EnqueueCloseDescriptorException(new IOException("close failed"));
        host.EnqueueCloseDescriptorException(new IOException("later cleanup"));
        for (var index = 0; index < 3; index++)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(1, await Tool("s/x/y/", "/first", "/next").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("yz\n", Output(host, FileDescriptor.StdOut));
        Assert.Equal("sed: /first: read error\n", Output(host, FileDescriptor.StdErr));
        Assert.Equal<FileDescriptor>([new(3), new(4)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadExceptionOrCancellationSurvivesOwnedCleanup(bool canceled)
    {
        var host = new TestOperationVisitor([]);
        host.EnqueueOpenFileDescriptor(3);
        Exception original = canceled ? new OperationCanceledException() : new IOException("read failed");
        host.EnqueueReadTask(Task.FromException<ReadResult>(original));
        host.EnqueueCloseDescriptorException(new IOException("cleanup"));

        Assert.Same(original, await Record.ExceptionAsync(() =>
            Tool("p", "/input").ExecuteAsync(host, CancellationToken.None)));
        Assert.Equal<FileDescriptor>([new(3)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task StoppedOutputRetainsFailureWithoutWritingToTheClosedMergedDescriptor(bool merged, bool writeFailure)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult("x\n"u8.ToArray(), ByteReadResult.Failure(2, new OperationError("read error\n"), true));
        host.EnqueueAppendResult(writeFailure ? DescriptorWriteResult.Failure(new OperationError("Write failed\n")) : DescriptorWriteResult.Closed);
        if (!merged)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(new CommandInvocation(
            "sed", [ShellValue.FromText("s/x/y/")], ShellPath.Root, [], FileDescriptor.StdIn,
            FileDescriptor.StdOut, merged ? FileDescriptor.StdOut : FileDescriptor.StdErr)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(merged ? 1 : 2, host.Appends.Count);
        Assert.Equal("y\n"u8.ToArray(), host.Appends[0].Content);
        if (!merged)
            Assert.Equal(writeFailure ? "sed: Write failed\n" : "sed: read error\n", Output(host, FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClosedMergedDiagnosticDoesNotOpenLaterInputs(bool writeFailure)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.ReadFailure);
        host.EnqueueCloseDescriptor();
        host.EnqueueAppendResult(writeFailure ? DescriptorWriteResult.Failure(new OperationError("Write failed\n")) : DescriptorWriteResult.Closed);
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(new CommandInvocation(
            "sed", [ShellValue.FromText("p"), ShellValue.FromText("/first"), ShellValue.FromText("/unopened")],
            ShellPath.Root, [], FileDescriptor.StdIn, FileDescriptor.StdOut, FileDescriptor.StdOut)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("sed: /first: Bad file descriptor\n"u8.ToArray(), Assert.Single(host.Appends).Content);
        Assert.Equal<FileDescriptor>([new(3)], host.ClosedDescriptors);
    }

    [Fact]
    public async Task FailedPayloadPreservesRawUnterminatedBytes()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        byte[] content = [0xff, (byte)'x', (byte)'\r', 0];
        host.EnqueueByteReadResult(content, ByteReadResult.Failure(content.Length, new OperationError("read error\n"), false));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(1, await Tool("").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(content, Assert.Single(host.Appends, append => append.Descriptor == FileDescriptor.StdOut).Content);
        Assert.Equal("sed: read error\n", Output(host, FileDescriptor.StdErr));
    }

    [Fact]
    public async Task InPlaceReadFailurePreservesOriginalAndBackupAndContinues()
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = 2 };
        host.AddFile("/first", "x\noriginal\n");
        host.AddFile("/first.bak", "previous backup\n");
        host.AddFile("/next", "x\n");
        host.BeforeDescriptorRead = descriptor =>
        {
            // Lose access during lookahead, after the first usable line was returned.
            if (host.ReadCallCount == 2)
                host.CloseDescriptorAsync(descriptor).GetAwaiter().GetResult();
        };

        Assert.Equal(1, await Tool("-i.bak", "s/x/y/", "/first", "/next").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("x\noriginal\n", host.ReadFile("/first"));
        Assert.Equal("previous backup\n", host.ReadFile("/first.bak"));
        Assert.Equal("y\n", host.ReadFile("/next"));
        Assert.Equal("x\n", host.ReadFile("/next.bak"));
        Assert.False(host.FileExists("/first.sed-tmp"));
        Assert.False(host.FileExists("/next.sed-tmp"));
        Assert.Equal("sed: /first: Bad file descriptor\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task InPlaceCancellationClosesInputAndRemovesStagedContent()
    {
        using var cancellation = new CancellationTokenSource();
        var host = new MockFileSystem { BeforeRead = cancellation.Cancel };
        host.AddFile("/input", "original\n");
        host.AddFile("/input.bak", "previous backup\n");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Tool("-i.bak", "s/x/y/", "/input").ExecuteAsync(host, cancellation.Token));
        Assert.Equal("original\n", host.ReadFile("/input"));
        Assert.Equal("previous backup\n", host.ReadFile("/input.bak"));
        Assert.False(host.FileExists("/input.sed-tmp"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task SuccessfulInputDoesNotHideCleanupFailure()
    {
        var host = new TestOperationVisitor([]);
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.EndOfFile);
        var failure = new IOException("cleanup");
        host.EnqueueCloseDescriptorException(failure);

        Assert.Same(failure, await Record.ExceptionAsync(() => Tool("p", "/input").ExecuteAsync(host, CancellationToken.None)));
        Assert.Equal<FileDescriptor>([new(3)], host.ClosedDescriptors);
    }

    private static Sed Tool(params string[] args) =>
        Assert.IsType<Sed>(SedTestTool.TryParse(Invocation(args)));

    private static CommandInvocation Invocation(string[] args) =>
        new("sed", args.Select(ShellValue.FromText).ToArray(), ShellPath.Root, [],
            FileDescriptor.StdIn, FileDescriptor.StdOut, FileDescriptor.StdErr);

    private static string Output(TestOperationVisitor host, FileDescriptor descriptor) =>
        Encoding.UTF8.GetString(host.Appends.Where(append => append.Descriptor == descriptor)
            .SelectMany(append => append.Content).ToArray());
}
