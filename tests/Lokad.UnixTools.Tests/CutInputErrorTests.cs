using System.Text;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class CutInputErrorTests
{
    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    public async Task Cut_ReportsReadFailureAfterRetainingAvailableRecords(bool file, bool terminated, bool zeroTerminated)
    {
        const string detail = "provider detail\r \n";
        var terminator = zeroTerminated ? "\0" : "\n";
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        var content = Encoding.UTF8.GetBytes("a\tb" + terminator + "last\tfield" + (terminated ? terminator : ""));
        host.EnqueueByteReadResult(content, ByteReadResult.Failure(content.Length, new OperationError(detail), reachedEoF: false));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        if (file)
        {
            host.EnqueueOpenFileDescriptor(3);
            host.EnqueueCloseDescriptor();
        }
        var standardError = new FileDescriptor(9);
        string[] arguments = ["-f1", .. zeroTerminated ? new[] { "-z" } : [], .. file ? new[] { "./input" } : []];
        var tool = Assert.IsType<Cut>(Cut.Parse(new CommandInvocation(
            "cut", arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdErr: standardError, stdIn: null, stdOut: null)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("a" + terminator + "last" + (terminated ? terminator : ""), Output(host, FileDescriptor.StdOut));
        Assert.Equal((file ? "cut: ./input: " : "cut: ") + detail, Output(host, standardError));
        Assert.Single(host.Appends, append => append.Descriptor == standardError);
        Assert.Equal<FileDescriptor>(file ? [new FileDescriptor(3)] : [], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false, "No such file or directory\n")]
    [InlineData(true, "Access denied.\n")]
    [InlineData(true, "Access denied.\r\n")]
    [InlineData(true, "Access denied.\n\n")]
    public async Task Cut_ContinuesAfterOpenFailureWithoutLosingDetails(bool suppliedDetail, string detail)
    {
        var host = new MockFileSystem();
        host.AddFile("/first", "a\tb\n");
        if (suppliedDetail)
            host.AddReadOpenError("/blocked", detail);
        host.AddFile("/last", "c\td\n");
        var tool = Assert.IsType<Cut>(Cut.Parse(
            new CommandInvocation("cut", [ShellValue.FromText("-f1"), ShellValue.FromText("./first"), ShellValue.FromText("./blocked"), ShellValue.FromText("./last")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("a\nc\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal($"cut: ./blocked: {detail}", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cut_ContinuesWithLaterOperandsAfterReadFailure(bool closeThrows)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueOpenFileDescriptor(4);
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.Failure(0, new OperationError("provider failed\n"), reachedEoF: false));
        host.EnqueueByteReadResult("c\td\n"u8.ToArray(), ByteReadResult.Success(4, reachedEoF: true));
        if (closeThrows)
            host.EnqueueCloseDescriptorException(new IOException("cleanup failed"));
        else
            host.EnqueueCloseDescriptor();
        host.EnqueueCloseDescriptor();
        for (var index = 0; index < 3; index++)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Cut>(Cut.Parse(
            new CommandInvocation("cut", [ShellValue.FromText("-f1"), ShellValue.FromText("./bad"), ShellValue.FromText("./good")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("c\n", Output(host, FileDescriptor.StdOut));
        Assert.Equal("cut: ./bad: provider failed\n", Output(host, FileDescriptor.StdErr));
        Assert.Equal<FileDescriptor>([new FileDescriptor(3), new FileDescriptor(4)], host.ClosedDescriptors);
    }

    [Fact]
    public async Task Cut_ReportsFailureEvenWhenItsRecordsAreSuppressed()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult("no fields"u8.ToArray(), ByteReadResult.Failure(9, error: new OperationError("read error\n"), reachedEoF: true));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Cut>(Cut.Parse(new CommandInvocation("cut", [ShellValue.FromText("-f1"), ShellValue.FromText("-s")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(string.Empty, Output(host, FileDescriptor.StdOut));
        Assert.Equal("cut: read error\n", Output(host, FileDescriptor.StdErr));
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false, "a\rb\tx\n", "a\rb\n")]
    [InlineData(true, "a\tb\0c\td\0", "a\0c\0")]
    [InlineData(false, "a\tb", "a\n")]
    public async Task Cut_PreservesRecordBytesAndTerminators(bool zeroTerminated, string input, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput(input);
        var tool = Assert.IsType<Cut>(Cut.Parse(new CommandInvocation(
            "cut", ((string[])(zeroTerminated ? ["-z", "-f1"] : ["-f1"])).Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Cut_ReportsToSeparateStderrWithoutWritingToStoppedMergedOutput(bool merged, bool writeFailure)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult("a\tb\n"u8.ToArray(),
            ByteReadResult.Failure(4, new OperationError("read failed\n"), reachedEoF: true));
        host.EnqueueCloseDescriptor();
        host.EnqueueAppendResult(writeFailure ? DescriptorWriteResult.WriteFailure : DescriptorWriteResult.Closed);
        if (!merged)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var standardError = merged ? FileDescriptor.StdOut : FileDescriptor.StdErr;

        Assert.Equal(1, await Parse(["./input", "./unopened"], standardError).ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(merged ? 1 : 2, host.Appends.Count);
        Assert.Equal(FileDescriptor.StdOut, host.Appends[0].Descriptor);
        Assert.Equal("a\n"u8.ToArray(), host.Appends[0].Content);
        if (!merged)
            Assert.Equal("cut: ./input: read failed\n", Output(host, standardError));
        Assert.Equal<FileDescriptor>([new(3)], host.ClosedDescriptors);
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
    public async Task Cut_StoppedDiagnosticsOnlyStopLaterInputsWhenMerged(bool merged, bool writeFailure, bool openFailure)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        var error = new OperationError("provider detail\r \n");
        if (openFailure)
            host.EnqueueFileOpenResult(FileOpenResult.Failed(error));
        else
        {
            host.EnqueueOpenFileDescriptor(3);
            host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.Failure(0, error, reachedEoF: false));
            host.EnqueueCloseDescriptor();
        }
        host.EnqueueAppendResult(writeFailure ? DescriptorWriteResult.WriteFailure : DescriptorWriteResult.Closed);
        var expectedClosed = new List<FileDescriptor>();
        if (!openFailure)
            expectedClosed.Add(new FileDescriptor(3));
        if (!merged)
        {
            host.EnqueueOpenFileDescriptor(4);
            host.EnqueueOpenFileDescriptor(5);
            host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.ReadFailure);
            host.EnqueueByteReadResult("c\td\n"u8.ToArray(), ByteReadResult.Success(4, reachedEoF: true));
            host.EnqueueCloseDescriptor();
            host.EnqueueCloseDescriptor();
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
            expectedClosed.AddRange([new(4), new(5)]);
        }
        var standardError = merged ? FileDescriptor.StdOut : FileDescriptor.StdErr;

        Assert.Equal(1, await Parse(["./bad", "./also-bad", "./good"], standardError).ExecuteAsync(host, CancellationToken.None));

        var diagnostic = Assert.Single(host.Appends, append => append.Descriptor == standardError);
        Assert.Equal("cut: ./bad: provider detail\r \n", Encoding.UTF8.GetString(diagnostic.Content));
        if (!merged)
            Assert.Equal("c\n", Output(host, FileDescriptor.StdOut));
        Assert.Equal(expectedClosed, host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Cut_ReportingExceptionOrCancellationSurvivesCleanup(bool canceled)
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
    public async Task Cut_SuccessDoesNotHideCleanupFailure()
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

    private static Cut Parse(string[] files, FileDescriptor standardError) =>
        Assert.IsType<Cut>(Cut.Parse(new CommandInvocation("cut",
            [ShellValue.FromText("-f1"), .. files.Select(ShellValue.FromText)], ShellPath.Root, [],
            FileDescriptor.StdIn, FileDescriptor.StdOut, standardError)));

    private static string Output(TestOperationVisitor host, FileDescriptor descriptor) =>
        Encoding.UTF8.GetString(host.Appends
            .Where(append => append.Descriptor == descriptor)
            .SelectMany(append => append.Content)
            .ToArray());
}
