using System.Text;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class SortReadErrorTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Sort_ReportsFailureAndSortsAvailableRecords(bool file, bool zeroTerminated)
    {
        const string detail = "provider detail\r \n";
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        var separator = zeroTerminated ? '\0' : '\n';
        var content = Encoding.UTF8.GetBytes($"b{separator}a");
        host.EnqueueByteReadResult(content, ByteReadResult.Failure(content.Length, new OperationError(detail), reachedEoF: false));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        if (file)
        {
            host.EnqueueOpenFileDescriptor(3);
            host.EnqueueCloseDescriptor();
        }
        var arguments = new List<string>();
        if (zeroTerminated)
            arguments.Add("-z");
        if (file)
            arguments.Add("./input");
        var standardError = new FileDescriptor(9);
        var tool = Assert.IsType<Sort>(Sort.TryParse(
            new CommandInvocation("sort", arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdErr: standardError, stdIn: null, stdOut: null)));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal($"a{separator}b{separator}", Output(host, FileDescriptor.StdOut));
        Assert.Equal((file ? "sort: ./input: " : "sort: ") + detail, Output(host, standardError));
        Assert.Single(host.Appends, append => append.Descriptor == standardError);
        Assert.Equal<FileDescriptor>(file ? [new FileDescriptor(3)] : [], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Sort_ContinuesAfterFailedInput(bool partialData, bool closeThrows)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueOpenFileDescriptor(4);
        var content = partialData ? "b\n"u8.ToArray() : [];
        host.EnqueueByteReadResult(content, ByteReadResult.Failure(content.Length, new OperationError("provider failed\n"), reachedEoF: true));
        host.EnqueueByteReadResult("a\n"u8.ToArray(), ByteReadResult.Success(2, reachedEoF: true));
        for (var index = 0; index < 2; index++)
        {
            if (closeThrows)
                host.EnqueueCloseDescriptorException(new IOException("cleanup failed"));
            else
                host.EnqueueCloseDescriptor();
        }
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Sort>(Sort.TryParse(
            new CommandInvocation("sort", [ShellValue.FromText("./bad"), ShellValue.FromText("./good")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(partialData ? "a\nb\n" : "a\n", Output(host, FileDescriptor.StdOut));
        Assert.Equal("sort: ./bad: provider failed\n", Output(host, FileDescriptor.StdErr));
        Assert.Equal<FileDescriptor>([new FileDescriptor(3), new FileDescriptor(4)], host.ClosedDescriptors);
    }

    [Fact]
    public async Task Sort_ReportsEmptyFailedStdinWithoutClosingIt()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.ReadFailure);
        host.EnqueueAppendResult(DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        var tool = Assert.IsType<Sort>(Sort.TryParse(new CommandInvocation("sort", [], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(string.Empty, Output(host, FileDescriptor.StdOut));
        Assert.Equal("sort: Bad file descriptor\n", Output(host, FileDescriptor.StdErr));
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(OperationErrorKind.PermissionDenied, "Permission denied\n")]
    [InlineData(OperationErrorKind.Unknown, "provider detail\r \n\n")]
    public async Task Sort_StopsAtFirstOpenFailure(OperationErrorKind kind, string detail)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueFileOpenResult(FileOpenResult.Failed(new OperationError(detail) { Kind = kind }));
        host.EnqueueByteReadResult("b\n"u8.ToArray(), ByteReadResult.Success(2, reachedEoF: true));
        host.EnqueueCloseDescriptor();
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(2, await Parse(["./first", "./blocked", "./last"], FileDescriptor.StdErr)
            .ExecuteAsync(host, CancellationToken.None));

        Assert.Empty(Output(host, FileDescriptor.StdOut));
        Assert.Equal("sort: cannot read: ./blocked: " + detail, Output(host, FileDescriptor.StdErr));
        Assert.Equal<FileDescriptor>([new(3)], host.ClosedDescriptors);
        Assert.Equal(2, host.ResolutionBatches.Count);
    }

    [Theory]
    [InlineData("missing a")]
    [InlineData("-n a missing b")]
    [InlineData("-u a b missing")]
    [InlineData("- missing b")]
    [InlineData("-m a missing b")]
    [InlineData("-o out a missing b")]
    [InlineData("--files0-from=list")]
    public async Task MissingOperandSuppressesPublication(string arguments)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "1\n2\n");
        host.AddFile("/b", "3\n");
        host.AddFile("/out", "original");
        host.AddFile("/list", "a\0missing\0b\0");
        host.SetStandardInput("4\n");

        Assert.Equal(2, await Parse(arguments.Split(' '), FileDescriptor.StdErr)
            .ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal("sort: cannot read: missing: No such file or directory\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("original", host.ReadFile("/out"));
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
    public async Task StoppedDiagnosticKeepsReadAndOpenFailurePolicies(bool merged, bool writeFailure, bool openFailure)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult("z\n"u8.ToArray(), ByteReadResult.Success(2, reachedEoF: true));
        host.EnqueueCloseDescriptor();
        var error = new OperationError("provider failed\n");
        var expectedClosed = new List<FileDescriptor> { new(3) };
        if (openFailure)
            host.EnqueueFileOpenResult(FileOpenResult.Failed(error));
        else
        {
            host.EnqueueOpenFileDescriptor(4);
            host.EnqueueByteReadResult("b\n"u8.ToArray(), ByteReadResult.Failure(2, error, reachedEoF: false));
            host.EnqueueCloseDescriptor();
            expectedClosed.Add(new(4));
        }
        host.EnqueueAppendResult(writeFailure ? DescriptorWriteResult.WriteFailure : DescriptorWriteResult.Closed);
        if (!merged && !openFailure)
        {
            host.EnqueueOpenFileDescriptor(5);
            host.EnqueueByteReadResult("a\n"u8.ToArray(), ByteReadResult.Failure(2, error, reachedEoF: true));
            host.EnqueueCloseDescriptor();
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
            expectedClosed.Add(new(5));
        }
        var standardError = merged ? FileDescriptor.StdOut : FileDescriptor.StdErr;

        Assert.Equal(2, await Parse(["./first", "./bad", "./last"], standardError)
            .ExecuteAsync(host, CancellationToken.None));

        var diagnostic = Assert.Single(host.Appends, append => append.Descriptor == standardError);
        Assert.Equal(openFailure ? "sort: cannot read: ./bad: provider failed\n" : "sort: ./bad: provider failed\n",
            Encoding.UTF8.GetString(diagnostic.Content));
        if (!merged)
            Assert.Equal(openFailure ? "" : "a\nb\nz\n", Output(host, FileDescriptor.StdOut));
        Assert.Equal(expectedClosed, host.ClosedDescriptors);
        Assert.Equal(merged || openFailure ? 2 : 3, host.ResolutionBatches.Count);
    }

    [Fact]
    public async Task Sort_StoppedMergedDiagnosticSuppressesBufferedStdinOutput()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult("b\na"u8.ToArray(), ByteReadResult.Failure(3, new OperationError("provider failed\n"), reachedEoF: true));
        host.EnqueueAppendResult(DescriptorWriteResult.Closed);

        Assert.Equal(2, await Parse([], FileDescriptor.StdOut).ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("sort: provider failed\n", Output(host, FileDescriptor.StdOut));
        Assert.Single(host.Appends);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Fact]
    public async Task FailedOpenStopsBeforeReadingLaterInputsEvenWhenStderrCloses()
    {
        var host = new MockFileSystem { AppendRemainsOpen = false };
        host.AddFile("/many", "unused");

        Assert.Equal(2, await Parse(["./missing", "./many"], FileDescriptor.StdErr)
            .ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("sort: cannot read: ./missing: No such file or directory\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(string.Empty, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(1, host.AppendCallCount);
        Assert.Equal(0, host.ReadBytesConsumed);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sort_ReportingExceptionOrCancellationSurvivesCleanup(bool canceled)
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
            Parse(["./input"], FileDescriptor.StdErr).ExecuteAsync(host, cancellation.Token)));
        Assert.Equal<FileDescriptor>([new(3)], host.ClosedDescriptors);
    }

    [Fact]
    public async Task Sort_SuccessDoesNotHideCleanupFailure()
    {
        var host = new TestOperationVisitor([]);
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.EndOfFile);
        var failure = new IOException("cleanup failed");
        host.EnqueueCloseDescriptorException(failure);

        Assert.Same(failure, await Record.ExceptionAsync(() =>
            Parse(["./input"], FileDescriptor.StdErr).ExecuteAsync(host, CancellationToken.None)));
        Assert.Equal<FileDescriptor>([new(3)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false, "b\ra\na\rb", "a\rb\nb\ra\n")]
    [InlineData(true, "b\0a", "a\0b\0")]
    public async Task Sort_PreservesPayloadAndTerminatesFinalRecord(bool zeroTerminated, string input, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput(input);
        var tool = Assert.IsType<Sort>(Sort.TryParse(
            new CommandInvocation("sort", ((string[])(zeroTerminated ? ["-z"] : [])).Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task NamedOutputWaitsForSuccessfulInputReadAndClose(bool readFails, bool closeFails)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult("b\na"u8.ToArray(), readFails
            ? ByteReadResult.Failure(3, new OperationError("read failed\n"), reachedEoF: true)
            : ByteReadResult.Success(3, reachedEoF: true));
        if (closeFails)
            host.EnqueueCloseDescriptorResult(new OperationError("close failed\n"));
        else
            host.EnqueueCloseDescriptor();
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(2, await Parse(["-o", "/a", "/a"], FileDescriptor.StdErr)
            .ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.WritableOpenRequests);
        Assert.Equal<FileDescriptor>([new(3)], host.ClosedDescriptors);
        Assert.Equal($"sort: /a: {(readFails ? "read" : "close")} failed\n", Output(host, FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task OwnedOutputReportsFirstFailureAndCloses(bool writeFails, bool closeFails)
    {
        var host = new MockFileSystem { FailOpenFileAppends = writeFails };
        host.SetStandardInput("b\na\n");
        if (closeFails)
            host.AfterDescriptorClose = _ => new OperationError("close failed\n");

        Assert.Equal(2, await Parse(["-o", "/out", "-"], FileDescriptor.StdErr)
            .ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(writeFails ? "" : "a\nb\n", host.ReadFile("/out"));
        Assert.Equal(writeFails ? "sort: /out: Write failed\n" : "sort: /out: close failed\n",
            host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task OutputBufferLimitCannotTruncateOriginal()
    {
        var host = new MockFileSystem { MemoryBudget = new MemoryGovernor(100_000) };
        host.AddFile("/a", "b\na\n");

        await Assert.ThrowsAsync<MemoryBudgetExceededException>(() =>
            Parse(["-o", "/a", "/a"], FileDescriptor.StdErr).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("b\na\n", host.ReadFile("/a"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task CheckRetainsOnlyAdjacentKeys()
    {
        var budget = new MemoryGovernor(512 * 1024);
        var host = new MockFileSystem { MemoryBudget = budget };
        host.AddFile("/a", string.Concat(Enumerable.Repeat("x 12.300\n", 50_000)));
        Assert.Equal(0, await Parse(["-c", "-k2,2n", "/a"], FileDescriptor.StdErr)
            .ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(0, budget.ReservedBytes);
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, host.AppendCallCount);
    }

    [Fact]
    public async Task QuietCheckStillReportsIoErrors()
    {
        var host = new MockFileSystem();
        Assert.Equal(2, await Parse(["-C", "/missing"], FileDescriptor.StdErr).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("sort: open failed: /missing: No such file or directory\n", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MergeRetainsOnlyPendingRecordsAndStopsOnOutputClosure(bool closeOutput)
    {
        var budget = new MemoryGovernor(1024 * 1024);
        var host = new MockFileSystem { MemoryBudget = budget, AppendRemainsOpen = !closeOutput };
        var first = string.Concat(Enumerable.Range(0, 40_000).Select(i => $"{2 * i}\n"));
        var second = string.Concat(Enumerable.Range(0, 40_000).Select(i => $"{2 * i + 1}\n"));
        host.AddFile("/a", first);
        host.AddFile("/b", second);

        Assert.Equal(0, await Parse(["-mnu", "/a", "/b"], FileDescriptor.StdErr)
            .ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, budget.ReservedBytes);
        if (closeOutput)
        {
            Assert.Equal(1, host.AppendCallCount);
            Assert.InRange(host.ReadBytesConsumed, 1, first.Length + second.Length - 1);
        }
        else
            Assert.Equal(string.Concat(Enumerable.Range(0, 80_000).Select(i => $"{i}\n")), host.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task MergeDefersNamedOutputUntilEveryInputCloses()
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "x\n");
        host.AddFile("/b", "y\n");
        host.AfterDescriptorClose = _ => new OperationError("close failed\n");
        Assert.Equal(2, await Parse(["-m", "-o", "/a", "/a", "/b"], FileDescriptor.StdErr)
            .ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("x\n", host.ReadFile("/a"));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal("sort: /a: close failed\n", host.GetOutput(FileDescriptor.StdErr));
    }

    private static Sort Parse(string[] arguments, FileDescriptor standardError) =>
        Assert.IsType<Sort>(Sort.TryParse(new CommandInvocation("sort",
            arguments.Select(ShellValue.FromText).ToArray(), ShellPath.Root, [],
            FileDescriptor.StdIn, FileDescriptor.StdOut, standardError)));

    private static string Output(TestOperationVisitor host, FileDescriptor descriptor) =>
        Encoding.UTF8.GetString(host.Appends
            .Where(append => append.Descriptor == descriptor)
            .SelectMany(append => append.Content)
            .ToArray());
}
