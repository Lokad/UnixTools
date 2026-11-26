using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed class RecordToolReadFailureTests
{
    private static readonly FileDescriptor StandardError = new(9);

    [Theory]
    [InlineData("diff", false, false)]
    [InlineData("diff", true, false)]
    [InlineData("diff", false, true)]
    [InlineData("diff", true, true)]
    [InlineData("diff -u", true, true)]
    [InlineData("diff -qw", false, false)]
    [InlineData("sdiff", false, false)]
    [InlineData("sdiff", true, false)]
    [InlineData("sdiff", false, true)]
    [InlineData("sdiff", true, true)]
    public async Task ReportOriginalOperandDuringPrefixOrCollection(
        string command, bool failRight, bool collectRemaining)
    {
        var host = CreateFileHost();
        var left = Utf8Text.Encode(collectRemaining ? "left\n" : "same\n");
        var right = Utf8Text.Encode(collectRemaining ? "right\n" : "same\n");
        host.EnqueueByteReadResult(left, ByteReadResult.Success(left.Length, reachedEoF: false));
        host.EnqueueByteReadResult(right, ByteReadResult.Success(right.Length, reachedEoF: false));
        var tail = "tail\r\nlast"u8.ToArray();
        var failure = ByteReadResult.Failure(tail.Length,
            new OperationError("provider detail\r \n"), reachedEoF: false);
        var success = ByteReadResult.Success(tail.Length, reachedEoF: true);
        host.EnqueueByteReadResult(tail, failRight ? success : failure);
        host.EnqueueByteReadResult(tail, failRight ? failure : success);
        if (command == "sdiff" && !collectRemaining)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        string[] operands = command == "sdiff" ? ["./left", "./right"]
            : ["-Lbefore", "-Lafter", "./left", "./right"];

        Assert.Equal(2, await Parse(command, operands, StandardError).ExecuteAsync(host, CancellationToken.None));

        var diagnostic = Assert.Single(host.Appends, append => append.Descriptor == StandardError);
        Assert.Equal($"{command.Split(' ')[0]}: ./{(failRight ? "right" : "left")}: provider detail\r \n",
            Utf8Text.Decode(diagnostic.Content));
        Assert.Equal([new FileDescriptor(4), new FileDescriptor(5)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("diff -qw")]
    [InlineData("diff -q --strip-trailing-cr")]
    public async Task BriefComparisonReportsFailureWithDifferingPartialRecords(string command)
    {
        var host = CreateFileHost();
        host.EnqueueByteReadResult("left\nunread"u8.ToArray(),
            ByteReadResult.Failure(11, new OperationError("read failed\n"), reachedEoF: false));
        host.EnqueueByteReadResult("right\nunread"u8.ToArray(), ByteReadResult.Success(12, reachedEoF: false));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(2, await Parse(command, ["./left", "./right"], StandardError).ExecuteAsync(host, CancellationToken.None));

        var diagnostic = Assert.Single(host.Appends);
        Assert.Equal(StandardError, diagnostic.Descriptor);
        Assert.Equal("diff: ./left: read failed\n", Utf8Text.Decode(diagnostic.Content));
        Assert.Equal([new FileDescriptor(4), new FileDescriptor(5)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task SdiffReportsSharedStdinOnce(bool outputCloses, bool outputFails)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult("same\nlast"u8.ToArray(),
            ByteReadResult.Failure(9, new OperationError("stdin failed\n"), reachedEoF: true));
        host.EnqueueAppendResult(outputFails ? DescriptorWriteResult.WriteFailure
            : outputCloses ? DescriptorWriteResult.Closed : DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(2, await Parse("sdiff", ["-", "-"], StandardError).ExecuteAsync(host, CancellationToken.None));

        Assert.Collection(host.Appends,
            output =>
            {
                Assert.Equal(FileDescriptor.StdOut, output.Descriptor);
                Assert.StartsWith("same", Utf8Text.Decode(output.Content));
                Assert.EndsWith("last", Utf8Text.Decode(output.Content));
            },
            diagnostic =>
            {
                Assert.Equal(StandardError, diagnostic.Descriptor);
                Assert.Equal("sdiff: -: stdin failed\n", Utf8Text.Decode(diagnostic.Content));
            });
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("diff", 2)]
    [InlineData("sdiff", 2)]
    [InlineData("comm", 1)]
    [InlineData("join", 1)]
    [InlineData("paste", 1)]
    public async Task ReportBothDistinctInputs(string command, int expectedExitCode)
    {
        var host = CreateFileHost();
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.ReadFailure);
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.ReadFailure);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(expectedExitCode, await Parse(command, ["./left", "./right"], StandardError)
            .ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(new[] { $"{command}: ./left: Bad file descriptor\n", $"{command}: ./right: Bad file descriptor\n" },
            host.Appends.Select(append => Utf8Text.Decode(append.Content)));
        Assert.All(host.Appends, append => Assert.Equal(StandardError, append.Descriptor));
        Assert.Equal([new FileDescriptor(4), new FileDescriptor(5)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("sdiff", false, false, 2)]
    [InlineData("sdiff", false, true, 2)]
    [InlineData("sdiff", true, false, 2)]
    [InlineData("sdiff", true, true, 2)]
    [InlineData("comm", false, false, 1)]
    [InlineData("comm", false, true, 1)]
    [InlineData("join", false, false, 1)]
    [InlineData("join", false, true, 1)]
    [InlineData("paste", false, false, 1)]
    [InlineData("paste", false, true, 1)]
    public async Task DoNotWriteToStoppedMergedOutput(
        string command, bool sharedStdin, bool writeFailure, int expectedExitCode)
    {
        var host = sharedStdin ? new TestOperationVisitor([]) { RecordAppends = true } : CreateFileHost();
        host.EnqueueByteReadResult("same\n"u8.ToArray(),
            ByteReadResult.Failure(5, new OperationError("read failed\n"), reachedEoF: true));
        if (!sharedStdin)
            host.EnqueueByteReadResult("same\n"u8.ToArray(), ByteReadResult.Success(5, reachedEoF: true));
        host.EnqueueAppendResult(writeFailure ? DescriptorWriteResult.WriteFailure : DescriptorWriteResult.Closed);
        // No further writes are queued after the shared stdout/stderr stops.
        string[] operands = sharedStdin ? ["-", "-"] : ["/left", "/right"];
        var tool = Parse(command, operands, FileDescriptor.StdOut);

        Assert.Equal(expectedExitCode, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Single(host.Appends);
        Assert.Equal<FileDescriptor>(sharedStdin ? [] : [new(4), new(5)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("diff", false, 2)]
    [InlineData("diff", true, 2)]
    [InlineData("comm", false, 1)]
    [InlineData("comm", true, 1)]
    [InlineData("join", false, 1)]
    [InlineData("join", true, 1)]
    [InlineData("paste", false, 1)]
    [InlineData("paste", true, 1)]
    public async Task StopReportingWhenDiagnosticsCloseOrFail(string command, bool writeFails, int expectedExitCode)
    {
        var host = CreateFileHost();
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.ReadFailure);
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.ReadFailure);
        host.EnqueueAppendResult(writeFails ? DescriptorWriteResult.WriteFailure : DescriptorWriteResult.Closed);

        Assert.Equal(expectedExitCode, await Parse(command, ["./left", "./right"], StandardError)
            .ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(StandardError, Assert.Single(host.Appends).Descriptor);
        Assert.Equal([new FileDescriptor(4), new FileDescriptor(5)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("diff")]
    [InlineData("sdiff")]
    [InlineData("comm")]
    [InlineData("join")]
    [InlineData("paste")]
    public async Task CancellationDuringReportingClosesOwnedInputs(string command)
    {
        var host = CreateFileHost();
        using var cancellation = new CancellationTokenSource();
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.ReadFailure);
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.EndOfFile);
        host.BeforeAppend = (_, _) =>
        {
            cancellation.Cancel();
            cancellation.Token.ThrowIfCancellationRequested();
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Parse(command, ["./left", "./right"], StandardError).ExecuteAsync(host, cancellation.Token));

        Assert.Equal([new FileDescriptor(4), new FileDescriptor(5)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("comm", false, "\t\ta\n\t\tb\n")]
    [InlineData("comm", true, "\t\ta\n\t\tb\n")]
    [InlineData("join", false, "a\nb\n")]
    [InlineData("join", true, "a\nb\n")]
    [InlineData("paste", false, "a\ta\nb\tb\n")]
    [InlineData("paste", true, "a\ta\nb\tb\n")]
    [InlineData("paste -s", false, "a\tb\na\tb\n")]
    [InlineData("paste -s", true, "a\tb\na\tb\n")]
    public async Task MergeToolsPreservePartialOutputAndOriginalError(
        string command, bool failRight, string expectedOutput)
    {
        var host = CreateFileHost();
        var content = "a\nb"u8.ToArray();
        var failure = ByteReadResult.Failure(content.Length, new OperationError("provider detail\r \n"), reachedEoF: false);
        var success = ByteReadResult.Success(content.Length, reachedEoF: true);
        host.EnqueueByteReadResult(content, failRight ? success : failure);
        host.EnqueueByteReadResult(content, failRight ? failure : success);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(1, await Parse(command, ["./left", "./right"], StandardError)
            .ExecuteAsync(host, CancellationToken.None));

        Assert.Collection(host.Appends,
            output =>
            {
                Assert.Equal(FileDescriptor.StdOut, output.Descriptor);
                Assert.Equal(expectedOutput, Utf8Text.Decode(output.Content));
            },
            diagnostic =>
            {
                Assert.Equal(StandardError, diagnostic.Descriptor);
                Assert.Equal($"{command.Split(' ')[0]}: ./{(failRight ? "right" : "left")}: provider detail\r \n",
                    Utf8Text.Decode(diagnostic.Content));
            });
        Assert.Equal([new FileDescriptor(4), new FileDescriptor(5)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PasteReportsSharedStdinOnce(bool serial)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult("a\nb"u8.ToArray(),
            ByteReadResult.Failure(3, new OperationError("stdin failed\n"), reachedEoF: false));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(1, await Parse(serial ? "paste -s" : "paste", ["-", "-"], StandardError)
            .ExecuteAsync(host, CancellationToken.None));

        Assert.Collection(host.Appends,
            output =>
            {
                Assert.Equal(FileDescriptor.StdOut, output.Descriptor);
                Assert.Equal(serial ? "a\tb\n\n" : "a\tb\n", Utf8Text.Decode(output.Content));
            },
            diagnostic =>
            {
                Assert.Equal(StandardError, diagnostic.Descriptor);
                Assert.Equal("paste: -: stdin failed\n", Utf8Text.Decode(diagnostic.Content));
            });
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("comm", false)]
    [InlineData("comm", true)]
    [InlineData("join", false)]
    [InlineData("join", true)]
    [InlineData("paste", false)]
    [InlineData("paste", true)]
    public async Task MergeToolsReportToSeparateStderrAfterOutputStops(string command, bool writeFailure)
    {
        var host = CreateFileHost();
        host.EnqueueByteReadResult("same\n"u8.ToArray(),
            ByteReadResult.Failure(5, new OperationError("read failed\n"), reachedEoF: true));
        host.EnqueueByteReadResult("same\n"u8.ToArray(), ByteReadResult.Success(5, reachedEoF: true));
        host.EnqueueAppendResult(writeFailure ? DescriptorWriteResult.WriteFailure : DescriptorWriteResult.Closed);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(1, await Parse(command, ["./left", "./right"], StandardError)
            .ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(2, host.Appends.Count);
        Assert.Equal(FileDescriptor.StdOut, host.Appends[0].Descriptor);
        Assert.Equal(StandardError, host.Appends[1].Descriptor);
        Assert.Equal($"{command}: ./left: read failed\n", Utf8Text.Decode(host.Appends[1].Content));
        Assert.Equal([new FileDescriptor(4), new FileDescriptor(5)], host.ClosedDescriptors);
    }

    private static TestOperationVisitor CreateFileHost()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(4);
        host.EnqueueOpenFileDescriptor(5);
        host.EnqueueCloseDescriptor();
        host.EnqueueCloseDescriptor();
        return host;
    }

    private static IShellTool Parse(string command, string[] operands, FileDescriptor standardError)
    {
        var words = command.Split(' ');
        var invocation = new CommandInvocation(words[0],
            [.. words[1..].Select(ShellValue.FromText), .. operands.Select(ShellValue.FromText)],
            ShellPath.Root, [], stdIn: null, stdOut: null, standardError);
        return words[0] switch
        {
            "diff" => Assert.IsType<Diff>(Diff.TryParse(invocation)),
            "sdiff" => Assert.IsType<Sdiff>(Sdiff.TryParse(invocation)),
            "comm" => Assert.IsType<Comm>(Comm.TryParse(invocation)),
            "join" => Assert.IsType<Join>(Join.TryParse(invocation)),
            _ => Assert.IsType<Paste>(Paste.TryParse(invocation))
        };
    }
}
