using System.Text;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class ColumnInputErrorTests
{
    [Theory]
    [InlineData("-t", "a\n", "b\n", 0, "a\nb\n")]
    [InlineData("-c80", "a\n", "b\n", 0, "a\tb\n")]
    [InlineData("-t", "", "", 1, "")]
    [InlineData("-t", "\n", "", 1, "")]
    public async Task Column_ReportsSkippedOperandsAndSucceedsWithUsableRows(
        string mode, string first, string last, int status, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", first);
        host.AddFile("/b", last);
        var tool = Parse([mode, "a", "missing", "b"], FileDescriptor.StdIn, FileDescriptor.StdErr);

        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("column: missing: No such file or directory\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false, false, "open")]
    [InlineData(true, true, "open")]
    [InlineData(false, true, "read")]
    [InlineData(true, false, "read")]
    [InlineData(false, false, "utf8")]
    [InlineData(true, true, "utf8")]
    public async Task Column_StoppedDiagnosticsOnlyStopInputsAndRenderingWhenMerged(
        bool merged, bool writeFailure, string failureSource)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult("z\n"u8.ToArray(), ByteReadResult.Success(2, reachedEoF: true));
        host.EnqueueCloseDescriptor();
        var error = new OperationError("provider failed\n");
        var expectedClosed = new List<FileDescriptor> { new(3) };
        if (failureSource == "open")
            host.EnqueueFileOpenResult(FileOpenResult.Failed(error));
        else
        {
            host.EnqueueOpenFileDescriptor(4);
            byte[] content = failureSource == "utf8" ? [(byte)'b', 10, 0xFF, 10] : "b\n"u8.ToArray();
            host.EnqueueByteReadResult(content, ByteReadResult.Failure(content.Length, error, reachedEoF: false));
            host.EnqueueCloseDescriptorException(new IOException("secondary close failure"));
            expectedClosed.Add(new(4));
        }
        host.EnqueueAppendResult(writeFailure ? DescriptorWriteResult.WriteFailure : DescriptorWriteResult.Closed);
        if (!merged)
        {
            host.EnqueueFileOpenResult(FileOpenResult.Failed(error));
            host.EnqueueOpenFileDescriptor(5);
            host.EnqueueByteReadResult("a\n"u8.ToArray(), ByteReadResult.Failure(2, error, reachedEoF: true));
            host.EnqueueCloseDescriptorException(new IOException("later close failure"));
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
            expectedClosed.Add(new(5));
        }
        var standardError = merged ? FileDescriptor.StdOut : FileDescriptor.StdErr;

        Assert.Equal(1, await Parse(["./first", "./bad", "./also-bad", "./last"], FileDescriptor.StdIn, standardError)
            .ExecuteAsync(host, CancellationToken.None));

        var diagnostic = Assert.Single(host.Appends, append => append.Descriptor == standardError);
        Assert.Equal("column: ./bad: " + error.Message,
            Encoding.UTF8.GetString(diagnostic.Content));
        if (!merged)
        {
            var output = Assert.Single(host.Appends, append => append.Descriptor == FileDescriptor.StdOut);
            Assert.Equal(failureSource switch
            {
                "open" => "z\ta\n",
                "utf8" => "z\tb\t\\xff\ta\n",
                _ => "z\tb\ta\n"
            }, Encoding.UTF8.GetString(output.Content));
        }
        Assert.Equal(expectedClosed, host.ClosedDescriptors);
        Assert.Equal(merged ? 2 : 4, host.ResolutionBatches.Count);
    }

    [Fact]
    public async Task Column_StoppedMergedDiagnosticSuppressesBufferedStdinOutput()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult("a\n"u8.ToArray(), ByteReadResult.Failure(2, new OperationError("provider failed\n"), reachedEoF: true));
        host.EnqueueAppendResult(DescriptorWriteResult.Closed);

        Assert.Equal(1, await Parse([], FileDescriptor.StdIn, FileDescriptor.StdOut).ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("column: standard input: provider failed\n", Encoding.UTF8.GetString(Assert.Single(host.Appends).Content));
        Assert.Empty(host.ClosedDescriptors);
    }

    [Fact]
    public async Task Column_ReleasesAliasedInputBeforeReportingAndPreservesUnreadRows()
    {
        byte[] content = [(byte)'a', 10, 0xFF, 10, (byte)'b', 10];
        var consumed = 0;
        var borrowed = false;
        var reads = 0;
        var memory = new MemoryGovernor(TestMemoryBudget.DefaultBytes);
        var owner = new DescriptorReadBufferOwner(count =>
        {
            consumed += count;
            borrowed = false;
        }, memory);
        var host = new TestOperationVisitor([])
        {
            MemoryBudget = memory,
            RecordAppends = true,
            ReadOverride = _ =>
            {
                reads++;
                borrowed = true;
                var remaining = content.AsMemory(consumed, reads == 1 ? 4 : content.Length - consumed);
                var result = reads == 1
                    ? ByteReadResult.Failure(remaining.Length, new OperationError("read failed\n"), false)
                    : ByteReadResult.Success(remaining.Length, reachedEoF: true);
                return ValueTask.FromResult(owner.Borrow(remaining, result, canRetain: true));
            },
            BeforeAppend = (descriptor, _) =>
            {
                Assert.False(borrowed);
                Assert.Equal(descriptor == FileDescriptor.StdErr ? 4 : content.Length, consumed);
            }
        };
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(1, await Parse(["-", "-"], FileDescriptor.StdErr, FileDescriptor.StdErr)
            .ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(2, reads);
        Assert.Equal(2, host.Appends.Count);
        Assert.Equal("column: standard input: read failed\n", Encoding.UTF8.GetString(host.Appends[0].Content));
        Assert.Equal("a\t\\xff\tb\n", Encoding.UTF8.GetString(host.Appends[1].Content));
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Column_ReportingExceptionOrCancellationFollowsCleanup(bool canceled)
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
            Parse(["./input"], FileDescriptor.StdIn, FileDescriptor.StdErr).ExecuteAsync(host, cancellation.Token)));
    }

    [Fact]
    public async Task Column_MemoryLimitStillSuppressesRenderingAfterStderrStops()
    {
        var host = new MockFileSystem { AppendRemainsOpen = false, MemoryBudget = new MemoryGovernor(512 * 1024) };
        host.AddFile("/many", new string('\n', 128 * 1024));

        Assert.Equal(1, await Parse(["-L", "./missing", "./many", "./unopened"], FileDescriptor.StdIn, FileDescriptor.StdErr)
            .ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("column: ./missing: No such file or directory\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(1, host.AppendCallCount);
        Assert.InRange(host.ReadBytesConsumed, 1, 128 * 1024 - 1);
        Assert.Equal(0, host.OpenFileCount);
    }

    private static Column Parse(string[] arguments, FileDescriptor standardInput, FileDescriptor standardError) =>
        Assert.IsType<Column>(Column.TryParse(new CommandInvocation("column",
            arguments.Select(ShellValue.FromText).ToArray(), ShellPath.Root, [],
            standardInput, FileDescriptor.StdOut, standardError)));
}
