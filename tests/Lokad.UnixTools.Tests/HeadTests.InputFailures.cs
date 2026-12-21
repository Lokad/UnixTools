using System.IO;
using System.Text;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tests.EndToEnd;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed partial class HeadTests
{
    [Theory]
    [InlineData("head - 0>/dev/null; printf '<%s>' \"$?\"", "<1>", "head: error reading 'standard input': Bad file descriptor\n")]
    [InlineData("head -c0 0>/dev/null; printf '<%s>' \"$?\"", "<0>", "")]
    [InlineData("printf abcdef | head -c2 - -; printf '<%s>' \"$?\"", "==> standard input <==\nab\n==> standard input <==\ncd<0>", "")]
    [InlineData("head -n1 /dev/null - /dev/null - 0>/dev/null; printf '<%s>' \"$?\"", "==> /dev/null <==\n\n==> standard input <==\n\n==> /dev/null <==\n\n==> standard input <==\n<1>", "head: error reading 'standard input': Bad file descriptor\nhead: error reading 'standard input': Bad file descriptor\n")]
    [InlineData("printf file > ./-; printf input | head -c2 ./- -; printf '<%s>' \"$?\"", "==> ./- <==\nfi\n==> standard input <==\nin<0>", "")]
    [InlineData("printf input | head -n1 missing-head-file - 2>&1; printf '<%s>' \"$?\"", "head: cannot open 'missing-head-file' for reading: No such file or directory\n==> standard input <==\ninput<1>", "")]
    [InlineData("head -n0 /dev/null missing-head-file /dev/null; printf '<%s>' \"$?\"", "==> /dev/null <==\n\n==> /dev/null <==\n<1>", "head: cannot open 'missing-head-file' for reading: No such file or directory\n")]
    [InlineData("head missing-head-file; printf '<%s>' \"$?\"", "<1>", "head: cannot open 'missing-head-file' for reading: No such file or directory\n")]
    [InlineData("head -n0 /dev/null - 0>/dev/null; printf '<%s>' \"$?\"", "==> /dev/null <==\n\n==> standard input <==\n<0>", "")]
    [InlineData("head 0>/dev/null 2>&1; printf '<%s>' \"$?\"", "head: error reading 'standard input': Bad file descriptor\n<1>", "")]
    [InlineData("head 0>/dev/null 2>&-; printf '<%s>' \"$?\"", "<1>", "")]
    [InlineData("exec 3<<<$'a\\nbcd'; head -c2 <&3; read -r rest <&3; printf '<%s>' \"$rest\"", "a\n<bcd>", "")]
    [InlineData("printf short | head -c100; printf '<%s>' \"$?\"", "short<0>", "")]
    [InlineData("head \"missing'head\"; printf '<%s>' \"$?\"", "<1>", "head: cannot open \"missing'head\" for reading: No such file or directory\n")]
    [InlineData("printf first > head-first; printf second > head-second; head -c2 head-first - head-second 0>/dev/null; printf '<%s>' \"$?\"", "==> head-first <==\nfi\n==> standard input <==\n\n==> head-second <==\nse<1>", "head: error reading 'standard input': Bad file descriptor\n")]
    [InlineData("printf 'a\\nb\\nc\\n' > head-lines; head -n1 - - < head-lines; printf '<%s>' \"$?\"", "==> standard input <==\na\n\n==> standard input <==\nb\n<0>", "")]
    [InlineData("printf 'a\\nb\\nc\\n' > head-lines; exec 3<head-lines; head -n1 <&3; read -r rest <&3; printf '<%s>' \"$rest\"", "a\n<b>", "")]
    [InlineData("head \"miss'\\$head\" 'miss\"head' \"miss'\\\"head\" \"miss'\\head\"; printf '<%s>' \"$?\"", "<1>", "head: cannot open 'miss'\\''$head' for reading: No such file or directory\nhead: cannot open 'miss\"head' for reading: No such file or directory\nhead: cannot open 'miss'\\''\"head' for reading: No such file or directory\nhead: cannot open 'miss'\\''\\head' for reading: No such file or directory\n")]
    [InlineData("head 0>/dev/null; printf '<%s>' \"$?\"", "<1>", "head: error reading 'standard input': Bad file descriptor\n")]
    [InlineData("head -c1 0>/dev/null; printf '<%s>' \"$?\"", "<1>", "head: error reading 'standard input': Bad file descriptor\n")]
    [InlineData("head -n0 0>/dev/null; printf '<%s>' \"$?\"", "<0>", "")]
    [InlineData("exec 3<<<abcdef; head -c1 <&3; read -r rest <&3; printf '<%s>' \"$rest\"", "a<bcdef>", "")]
    public async Task Head_InputOrderLimitsAndDiagnostics(string script, string output, string error)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([]));
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(Encoding.UTF8.GetBytes(output), result.Host.StandardOutput.Content.ToArray());
        Assert.Equal(Encoding.UTF8.GetBytes(error), result.Host.StandardError.Content.ToArray());
    }

    // MSYS closed-input setup and native pipe read-ahead are not Lokad's bounded-read contract.
    [Theory]
    [InlineData("head 0<&-; printf '<%s>' \"$?\"", "<1>", "head: error reading 'standard input': Bad file descriptor\n")]
    [InlineData("head -n0 0<&-; printf '<%s>' \"$?\"", "<0>", "")]
    [InlineData("printf 'a\\nb\\nc\\n' | head -n1 - -; printf '<%s>' \"$?\"", "==> standard input <==\na\n\n==> standard input <==\nb\n<0>", "")]
    [InlineData("exec 3<<<$'a\\nb\\nc'; head -n1 <&3; read -r rest <&3; printf '<%s>' \"$rest\"", "a\n<b>", "")]
    public async Task Head_PreservesThePlatformReadContract(string script, string output, string error)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([]));
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(output, result.StdOut);
        Assert.Equal(error, result.StdErr);
    }

    [Fact]
    public async Task Head_ByteLimitPreservesUndecodableAndNulBytes()
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "printf '\\377\\000\\r\\nZ' | head -c4; printf '<%s>' \"$?\"",
            EndToEndHarness.BuildTree([]));
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(new byte[] { 0xff, 0, 13, 10, (byte)'<', (byte)'0', (byte)'>' },
            result.Host.StandardOutput.Content.ToArray());
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task Head_BoundsByteRefillsAndPreservesTheUnreadSuffix()
    {
        var host = new MockFileSystem();
        host.SetStandardInput(new string('x', 65_537) + "tail");
        var sizes = new List<int>();
        host.BeforeReadBuffer = sizes.Add;
        var tool = Assert.IsType<Head>(Head.TryParse(BuildInvocation("head", "-c", "65537")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(new string('x', 65_537), host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(new[] { 65_536, 1 }, sizes);
        Assert.Equal(65_537, host.ReadBytesConsumed);
        var tail = await host.ReadLineAsync(FileDescriptor.StdIn, CancellationToken.None);
        Assert.Equal("tail", Encoding.UTF8.GetString(tail.Content.Span));
    }

    [Fact]
    public async Task Head_BoundsLineRefillsAndPreservesTheUnreadSuffix()
    {
        var host = new MockFileSystem();
        host.SetStandardInput(string.Concat(Enumerable.Range(1, 131).Select(number => $"{number}\n")));
        var tool = Assert.IsType<Head>(Head.TryParse(BuildInvocation("head", "-n", "129")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(string.Concat(Enumerable.Range(1, 129).Select(number => $"{number}\n")),
            host.GetOutput(FileDescriptor.StdOut));
        var tail = await host.ReadLineAsync(FileDescriptor.StdIn, CancellationToken.None);
        Assert.Equal("130\n", Encoding.UTF8.GetString(tail.Content.Span));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Head_PartialFailureAtTheByteLimitIsReported(bool knownCause)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult("x"u8.ToArray(),
            ByteReadResult.Failure(1, knownCause ? new OperationError("Input/output error\n") : new OperationError("read error\n"),
                reachedEoF: true));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        var tool = Assert.IsType<Head>(Head.TryParse(BuildInvocation("head", "-c1")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal<FileDescriptor>([FileDescriptor.StdOut, FileDescriptor.StdErr],
            host.Appends.Select(append => append.Descriptor));
        Assert.Equal("x"u8.ToArray(), host.Appends[0].Content);
        Assert.Equal(knownCause ? "head: error reading 'standard input': Input/output error\n"
                : "head: error reading 'standard input': read error\n",
            Encoding.UTF8.GetString(host.Appends[1].Content));
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("-n")]
    [InlineData("-c")]
    public async Task Head_ReadFailureClosesOwnedInputAndContinues(string mode)
    {
        var host = new TestOperationVisitor([]);
        host.EnqueueOpenFileDescriptor(9);
        host.EnqueueOpenFileDescriptor(10);
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty,
            ByteReadResult.Failure(0, OperationError.BadFileDescriptor, reachedEoF: false));
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.EndOfFile);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueCloseDescriptorException(new IOException("close failed"));
        host.EnqueueCloseDescriptor();
        host.EnqueueCloseDescriptor();
        var tool = Assert.IsType<Head>(Head.TryParse(BuildInvocation("head", mode, "1", "first", "second")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(new FileDescriptor[] { new(9), new(10) }, host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Head_ClosesOwnedInputWithoutMaskingExceptionsOrCancellation(bool canceled)
    {
        var host = new TestOperationVisitor([]);
        host.EnqueueOpenFileDescriptor(9);
        Exception failure = canceled
            ? new OperationCanceledException(new CancellationToken(canceled: true))
            : new IOException("read");
        host.EnqueueReadTask(Task.FromException<ReadResult>(failure));
        host.EnqueueCloseDescriptorException(new IOException("cleanup"));
        var tool = Assert.IsType<Head>(Head.TryParse(BuildInvocation("head", "input")));

        var actual = await Assert.ThrowsAnyAsync<Exception>(() => tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Same(failure, actual);
        Assert.Equal(new FileDescriptor[] { new(9) }, host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Head_LaterCleanupDoesNotReplaceEarlierInputFailure(bool readFailure, bool closeThrows)
    {
        var host = new TestOperationVisitor([]);
        if (readFailure)
        {
            host.EnqueueOpenFileDescriptor(9);
            host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty,
                ByteReadResult.Failure(0, OperationError.BadFileDescriptor, reachedEoF: false));
            host.EnqueueAppendResult(DescriptorWriteResult.Open); // First operand's header.
            host.EnqueueCloseDescriptor();
        }
        else
            host.EnqueueFileOpenResult(FileOpenResult.Failed(OperationError.BadFileDescriptor));
        host.EnqueueOpenFileDescriptor(10);
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.EndOfFile);
        host.EnqueueAppendResult(DescriptorWriteResult.Open); // First operand's diagnostic.
        host.EnqueueAppendResult(DescriptorWriteResult.Open); // Second operand's header.
        if (closeThrows)
            host.EnqueueCloseDescriptorException(new IOException("later cleanup"));
        else
            host.EnqueueCloseDescriptor();
        var tool = Assert.IsType<Head>(Head.TryParse(BuildInvocation("head", "-n1", "first", "second")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        var expectedCloses = new List<FileDescriptor>();
        if (readFailure)
            expectedCloses.Add(new(9));
        expectedCloses.Add(new(10));
        Assert.Equal(expectedCloses, host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task Head_DiagnosticClosureStopsOnlyMergedOutput(bool readFailure, bool mergedOutput, bool writeFailure)
    {
        var reads = 0;
        var host = new TestOperationVisitor([]) { RecordAppends = true, BeforeReadBytes = () => reads++ };
        if (readFailure)
        {
            host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty,
                ByteReadResult.Failure(0, OperationError.BadFileDescriptor, reachedEoF: false));
            host.EnqueueAppendResult(DescriptorWriteResult.Open); // Borrowed stdin's header.
        }
        else
            host.EnqueueFileOpenResult(FileOpenResult.Failed(OperationError.BadFileDescriptor));
        host.EnqueueAppendResult(writeFailure ? DescriptorWriteResult.Failure(new OperationError("Write failed\n")) : DescriptorWriteResult.Closed);
        if (!mergedOutput)
        {
            host.EnqueueOpenFileDescriptor(9);
            host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.EndOfFile);
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
            host.EnqueueCloseDescriptor();
        }
        // No later open/read is queued for merged output: even attempting it must fail this test.
        var invocation = new CommandInvocation("head",
            [ShellValue.FromText("-n1"), ShellValue.FromText(readFailure ? "-" : "missing"), ShellValue.FromText("later")],
            ShellPath.Root, [], FileDescriptor.StdIn, FileDescriptor.StdOut,
            mergedOutput ? FileDescriptor.StdOut : FileDescriptor.StdErr);
        var tool = Assert.IsType<Head>(Head.TryParse(invocation));

        Assert.Equal(1,
            await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal((readFailure ? 1 : 0) + (mergedOutput ? 0 : 1), reads);
        Assert.Equal((readFailure ? 1 : 0) + (mergedOutput ? 1 : 2), host.Appends.Count);
        var diagnostic = host.Appends[readFailure ? 1 : 0];
        Assert.Equal(mergedOutput ? FileDescriptor.StdOut : FileDescriptor.StdErr, diagnostic.Descriptor);
        Assert.Equal(readFailure
                ? "head: error reading 'standard input': Bad file descriptor\n"
                : "head: cannot open 'missing' for reading: Bad file descriptor\n",
            Encoding.UTF8.GetString(diagnostic.Content));
        Assert.Equal<FileDescriptor>(mergedOutput ? [] : [new(9)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Head_MergedReadDiagnosticDoesNotWriteAfterDataOutputStops(bool appendFailed)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult("x\n"u8.ToArray(),
            ByteReadResult.Failure(2, OperationError.BadFileDescriptor, reachedEoF: false));
        host.EnqueueAppendResult(!appendFailed
            ? DescriptorWriteResult.Closed : DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        var invocation = new CommandInvocation("head", [ShellValue.FromText("-n1")],
            ShellPath.Root, [], FileDescriptor.StdIn, FileDescriptor.StdOut, FileDescriptor.StdOut);
        var tool = Assert.IsType<Head>(Head.TryParse(invocation));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        var output = Assert.Single(host.Appends);
        Assert.Equal(FileDescriptor.StdOut, output.Descriptor);
        Assert.Equal("x\n"u8.ToArray(), output.Content);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Fact]
    public async Task Head_DoesNotHideCleanupFailureAfterSuccessfulRead()
    {
        var host = new TestOperationVisitor([]);
        host.EnqueueOpenFileDescriptor(9);
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.EndOfFile);
        var failure = new IOException("cleanup");
        host.EnqueueCloseDescriptorException(failure);
        var tool = Assert.IsType<Head>(Head.TryParse(BuildInvocation("head", "-c1", "input")));

        var actual = await Assert.ThrowsAsync<IOException>(() => tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Same(failure, actual);
        Assert.Equal(new FileDescriptor[] { new(9) }, host.ClosedDescriptors);
    }
}
