using System.Text;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class TextInputFailureTests
{
    public static IEnumerable<object[]> Commands() => new[] { "cat", "wc", "nl", "uniq" }.Select(name => new object[] { name });

    public static IEnumerable<object[]> MultipleInputs() =>
        Commands().Where(row => (string)row[0] != "uniq");

    public static IEnumerable<object[]> MultipleInputOutputStops() =>
        OutputStops().Where(row => (string)row[0] != "uniq");

    public static IEnumerable<object[]> PartialReads()
    {
        foreach (var command in Commands())
        foreach (var file in new[] { false, true })
        foreach (var final in new[] { false, true })
        foreach (var knownCause in new[] { false, true })
            yield return [command[0], file, final, knownCause];
    }

    [Theory]
    [MemberData(nameof(PartialReads))]
    public async Task PartialBytesSurviveTerminalFailure(string command, bool file, bool final, bool knownCause)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        var bytes = "a\r\0\na\r\0\nlast"u8.ToArray();
        host.EnqueueByteReadResult(bytes, ByteReadResult.Failure(bytes.Length,
            knownCause ? new OperationError("Input/output error\n") : new OperationError("read error\n"), final));
        if (file)
        {
            host.EnqueueOpenFileDescriptor(3);
            host.EnqueueCloseDescriptor();
        }
        for (var index = 0; index < 5; index++)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var stderr = new FileDescriptor(9);

        Assert.Equal(1, await Parse(command, file ? ["./input"] : [], stderr).ExecuteAsync(host, CancellationToken.None));

        var expected = command switch
        {
            "wc" => file ? "      2       5      12 ./input\n" : "      2       5      12\n",
            "nl" => "     1\ta\r\0\n     2\ta\r\0\n     3\tlast\n",
            "uniq" => "a\r\0\nlast\n",
            _ => "a\r\0\na\r\0\nlast"
        };
        Assert.Equal(expected, Output(host, FileDescriptor.StdOut));
        var name = file ? "./input: " : command == "cat" ? "-: " : "";
        Assert.Equal(command + ": " + name + (knownCause ? "Input/output error\n" : "read error\n"), Output(host, stderr));
        Assert.Equal<FileDescriptor>(file ? [new(3)] : [], host.ClosedDescriptors);
    }

    [Theory]
    [MemberData(nameof(MultipleInputs))]
    public async Task ContinueAfterFailedInputAndCleanup(string command)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueOpenFileDescriptor(4);
        host.EnqueueByteReadResult("a\na\n"u8.ToArray(), ByteReadResult.Failure(4, new OperationError("read error\n"), false));
        host.EnqueueByteReadResult("b\n"u8.ToArray(), ByteReadResult.Success(2, true));
        host.EnqueueCloseDescriptorException(new IOException("close failed"));
        host.EnqueueCloseDescriptor();
        for (var index = 0; index < 5; index++)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(1, await Parse(command, ["./bad", "./good"], FileDescriptor.StdErr).ExecuteAsync(host, CancellationToken.None));

        var expected = command switch
        {
            "wc" => "      2       2       4 ./bad\n      1       1       2 ./good\n      3       3       6 total\n",
            "nl" => "     1\ta\n     2\ta\n     3\tb\n",
            _ => "a\na\nb\n"
        };
        Assert.Equal(expected, Output(host, FileDescriptor.StdOut));
        Assert.Equal(command + ": ./bad: read error\n", Output(host, FileDescriptor.StdErr));
        Assert.Equal<FileDescriptor>([new(3), new(4)], host.ClosedDescriptors);
    }

    [Theory]
    [MemberData(nameof(MultipleInputs))]
    public async Task StdinDashIsBorrowedAndDotDashRemainsAFile(string command)
    {
        var host = new MockFileSystem();
        host.AddFile("/-", "file\n");
        host.SetStandardInput("stdin\n");

        Assert.Equal(0, await Parse(command, ["./-", "-", "-"], FileDescriptor.StdErr).ExecuteAsync(host, CancellationToken.None));

        var expected = command switch
        {
            "wc" => "      1       1       5 ./-\n      1       1       6 -\n      0       0       0 -\n      2       2      11 total\n",
            "nl" => "     1\tfile\n     2\tstdin\n",
            _ => "file\nstdin\n"
        };
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [MemberData(nameof(MultipleInputs))]
    public async Task OpenFailureRetainsCauseAndContinues(string command)
    {
        var host = new MockFileSystem();
        host.AddReadOpenError("/denied", "Permission denied\n");
        host.AddFile("/good", "a\n");
        Assert.Equal(1, await Parse(command, ["denied", "good"], FileDescriptor.StdErr).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(command + ": denied: Permission denied\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.NotEmpty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    public static IEnumerable<object[]> OutputStops()
    {
        foreach (var command in Commands())
        foreach (var failure in new[] { false, true })
            yield return [command[0], failure];
    }

    [Theory]
    [MemberData(nameof(OutputStops))]
    public async Task OutputClosureOrFailureStopsBeforeLaterOperands(string command, bool failure)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult("a\nb\n"u8.ToArray(), ByteReadResult.Success(4, true));
        host.EnqueueAppendResult(failure ? DescriptorWriteResult.Failure(new OperationError("Write failed\n")) : DescriptorWriteResult.Closed);
        if (failure)
            host.EnqueueCloseDescriptorException(new IOException("cleanup"));
        else
            host.EnqueueCloseDescriptor();

        Assert.Equal(failure ? 1 : 0,
            await Parse(command, command == "uniq" ? ["first"] : ["first", "never-open"], FileDescriptor.StdErr).ExecuteAsync(host, CancellationToken.None));
        Assert.Single(host.Appends);
        Assert.Equal<FileDescriptor>([new(3)], host.ClosedDescriptors);
    }

    [Theory]
    [MemberData(nameof(OutputStops))]
    public async Task PrimaryExceptionOrCancellationSurvivesCleanup(string command, bool cancellation)
    {
        var host = new TestOperationVisitor([]);
        Exception primary = cancellation ? new OperationCanceledException() : new IOException("read");
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueReadTask(Task.FromException<ReadResult>(primary));
        host.EnqueueCloseDescriptorException(new IOException("cleanup"));

        Assert.Same(primary, await Record.ExceptionAsync(() =>
            Parse(command, ["input"], FileDescriptor.StdErr).ExecuteAsync(host, CancellationToken.None)));
        Assert.Equal<FileDescriptor>([new(3)], host.ClosedDescriptors);
    }

    [Theory]
    [MemberData(nameof(Commands))]
    public async Task PendingReadCancellationStillClosesOwnedInput(string command)
    {
        using var cancellation = new CancellationTokenSource();
        var pending = new TaskCompletionSource<ReadResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var host = new TestOperationVisitor([]);
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueReadTask(pending.Task);
        host.EnqueueCloseDescriptor();
        var execution = Parse(command, ["input"], FileDescriptor.StdErr).ExecuteAsync(host, cancellation.Token);
        cancellation.Cancel();
        pending.SetCanceled(cancellation.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution);
        Assert.Equal<FileDescriptor>([new(3)], host.ClosedDescriptors);
    }

    [Theory]
    [MemberData(nameof(Commands))]
    public async Task SuccessfulReadDoesNotHideCleanupFailure(string command)
    {
        var host = new TestOperationVisitor([]);
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueReadResult(ReadResult.EndOfFile);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueCloseDescriptorException(new IOException("close failed"));

        await Assert.ThrowsAsync<IOException>(() =>
            Parse(command, ["input"], FileDescriptor.StdErr).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal<FileDescriptor>([new(3)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("-d", "a\n", "")]
    [InlineData("-u", "a\na\n", "")]
    [InlineData("-d", "a\na\n", "a\n")]
    [InlineData("-u", "a\n", "a\n")]
    [InlineData("-ci", "A\r\0\na\r\0\nb", "      2 A\r\0\n      1 b\n")]
    public async Task UniqRetainsFinalGroupsBeforeDiagnosingFailure(string option, string content, string expected)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult(bytes, ByteReadResult.Failure(bytes.Length, new OperationError("read error\n"), false));
        for (var index = 0; index < 3; index++)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(1, await Parse("uniq", [option], FileDescriptor.StdErr).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, Output(host, FileDescriptor.StdOut));
        Assert.Equal("uniq: read error\n", Output(host, FileDescriptor.StdErr));
        Assert.Equal(FileDescriptor.StdErr, host.Appends[^1].Descriptor);
    }

    [Theory]
    [InlineData("cat", "-n", "a\n", "b\n", "     1\ta\n     2\tb\n")]
    [InlineData("cat", "-s", "a\n\n", "\nb\n", "a\n\nb\n")]
    [InlineData("nl", "-ha", "\\:\\:\\:\na\n", "b\n", "\n     1\ta\n     2\tb\n")]
    public async Task FormattingStateSurvivesFailedOperand(string command, string option, string first, string last, string expected)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueOpenFileDescriptor(4);
        var bytes = Encoding.UTF8.GetBytes(first);
        host.EnqueueByteReadResult(bytes, ByteReadResult.Failure(bytes.Length, new OperationError("read error\n"), true));
        bytes = Encoding.UTF8.GetBytes(last);
        host.EnqueueByteReadResult(bytes, ByteReadResult.Success(bytes.Length, true));
        host.EnqueueCloseDescriptor();
        host.EnqueueCloseDescriptor();
        for (var index = 0; index < 6; index++)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(1, await Parse(command, [option, "bad", "good"], FileDescriptor.StdErr).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, Output(host, FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("cat")]
    [InlineData("nl")]
    [InlineData("uniq")]
    public async Task MalformedUtf8RemainsBytesOnFailedInput(string command)
    {
        byte[] input = [0xFF, 0xFE, 13, 0, 10];
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult(input, ByteReadResult.Failure(input.Length, new OperationError("read error\n"), false));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        Assert.Equal(1, await Parse(command, [], FileDescriptor.StdErr).ExecuteAsync(host, CancellationToken.None));
        var output = Assert.Single(host.Appends, append => append.Descriptor == FileDescriptor.StdOut);
        Assert.Equal(command == "nl" ? [.. "     1\t"u8, .. input] : input, output.Content);
    }

    [Theory]
    [MemberData(nameof(MultipleInputs))]
    public async Task RepeatedStdinRemainsBorrowedAfterFailures(string command)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.ReadFailure);
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.ReadFailure);
        for (var index = 0; index < 5; index++)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        Assert.Equal(1, await Parse(command, ["-", "-"], FileDescriptor.StdErr).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(command + ": -: Bad file descriptor\n" + command + ": -: Bad file descriptor\n",
            Output(host, FileDescriptor.StdErr));
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [MemberData(nameof(MultipleInputOutputStops))]
    public async Task UnwritableDiagnosticPreservesLaterOutputAndFailedStatus(string command, bool failure)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueOpenFileDescriptor(4);
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.ReadFailure);
        host.EnqueueByteReadResult("a\n"u8.ToArray(), ByteReadResult.Success(2, true));
        if (command == "wc")
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(failure ? DescriptorWriteResult.Failure(new OperationError("Write failed\n")) : DescriptorWriteResult.Closed);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueCloseDescriptorException(new IOException("cleanup"));
        host.EnqueueCloseDescriptor();
        Assert.Equal(1, await Parse(command, ["bad", "good"], FileDescriptor.StdErr).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(command switch
        {
            "wc" => "      0       0       0 bad\n      1       1       2 good\n      1       1       2 total\n",
            "nl" => "     1\ta\n",
            _ => "a\n"
        }, Output(host, FileDescriptor.StdOut));
        Assert.Single(host.Appends, append => append.Descriptor == FileDescriptor.StdErr);
        Assert.Equal<FileDescriptor>([new(3), new(4)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PlainCatForwardsBoundedByteChunksIncludingAFailedFinalRead(bool failure)
    {
        var content = Enumerable.Repeat((byte)'a', 96 * 1024).ToArray();
        content[1] = (byte)'\n';
        content[32768] = 0xFF;
        content[65535] = (byte)'\r';
        content[65536] = 0;
        content[^1] = (byte)'\n';
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult(content, failure
            ? ByteReadResult.Failure(content.Length, new OperationError("read error\n"), true)
            : ByteReadResult.Success(content.Length, true));
        for (var index = 0; index < 3; index++)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(failure ? 1 : 0, await Parse("cat", [], FileDescriptor.StdErr).ExecuteAsync(host, CancellationToken.None));

        var writes = host.Appends.Where(append => append.Descriptor == FileDescriptor.StdOut).ToArray();
        Assert.Equal([64 * 1024, 32 * 1024], writes.Select(write => write.Content.Length));
        Assert.Equal(content, writes.SelectMany(write => write.Content).ToArray());
        Assert.Equal(failure ? "cat: -: read error\n" : "", Output(host, FileDescriptor.StdErr));
        Assert.Empty(host.ClosedDescriptors);
    }

    private static IShellTool Parse(string command, IReadOnlyList<string> arguments, FileDescriptor stderr)
    {
        var invocation = new CommandInvocation(command, arguments.Select(ShellValue.FromText).ToArray(), ShellPath.Root, [],
            FileDescriptor.StdIn, FileDescriptor.StdOut, stderr);
        return command switch
        {
            "cat" => Assert.IsType<Cat>(Cat.TryParse(invocation)),
            "wc" => Assert.IsType<Wc>(Wc.TryParse(invocation)),
            "nl" => Assert.IsType<Nl>(Nl.TryParse(invocation)),
            "uniq" => Assert.IsType<Uniq>(Uniq.TryParse(invocation)),
            _ => throw new ArgumentOutOfRangeException(nameof(command))
        };
    }

    private static string Output(TestOperationVisitor host, FileDescriptor descriptor) =>
        Encoding.UTF8.GetString(host.Appends.Where(append => append.Descriptor == descriptor)
            .SelectMany(append => append.Content).ToArray());
}
