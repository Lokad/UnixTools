using System.Text;
using Lokad.UnixTools.Examples;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class GrepReadErrorTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AlternativeCountKeepsMatchingRowsInAFailedWindow(bool bulk)
    {
        IUnixSearchRegexEngine provider = bulk ? PcreNetSearchRegexEngine.Instance : new Utf8RegexSearchEngine();
        var tool = Assert.IsType<Grep>(Grep.TryParse(BuildInvocation("grep", "-aEc", "x|y"),
            UnixToolOptions.Default.WithSearchRegexEngine(provider)));
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        var bytes = "other\nxx\nxy\nx\0y\n"u8.ToArray();
        host.EnqueueByteReadResult(bytes, ByteReadResult.Failure(bytes.Length, new OperationError("read error\n"), true));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("3\n", Output(host, FileDescriptor.StdOut));
        Assert.Equal("grep: (standard input): read error\n", Output(host, FileDescriptor.StdErr));
        Assert.Equal(FileDescriptor.StdErr, host.Appends[^1].Descriptor);
    }

    [Theory]
    [InlineData("-n", "1:x\n2:xx\n", false)]
    [InlineData("-q", "", true)]
    [InlineData("-l", "(standard input)\n", false)]
    [InlineData("-m1", "x\n", true)]
    [InlineData("-c", "2\n", false)]
    [InlineData("-o", "x\nx\nx\n", true)]
    [InlineData("-B1", "x\nxx\n", false)]
    public async Task FailedBatchRetainsSelectedOutputAndReportsError(string option, string expected, bool final)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult("x\nxx\n"u8.ToArray(), ByteReadResult.Failure(5, new OperationError("read error\n"), final));
        for (var index = 0; index < 5; index++)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(2, await Tool(option, "x").ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(expected, Output(host, FileDescriptor.StdOut));
        Assert.Equal("grep: (standard input): read error\n", Output(host, FileDescriptor.StdErr));
        Assert.Equal(FileDescriptor.StdErr, host.Appends[^1].Descriptor);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SuccessfulPrefixSurvivesLaterReadFailure(bool silent)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult("x\n"u8.ToArray(), ByteReadResult.Success(2, reachedEoF: false));
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.ReadFailure);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        if (!silent)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(2, await Tool(silent ? ["-s", "x"] : ["x"]).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("x\n", Output(host, FileDescriptor.StdOut));
        Assert.Equal(silent ? "" : "grep: (standard input): Bad file descriptor\n", Output(host, FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedInputIsClosedAndLaterFilesAreSearched(bool closeThrows)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueOpenFileDescriptor(4);
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.Failure(0, new OperationError("read error\n"), false));
        host.EnqueueByteReadResult("x\n"u8.ToArray(), ByteReadResult.Success(2, reachedEoF: true));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        if (closeThrows)
            host.EnqueueCloseDescriptorException(new IOException("cleanup"));
        else
            host.EnqueueCloseDescriptorException(new IOException("close failed"));
        host.EnqueueCloseDescriptorException(new IOException("later cleanup"));

        Assert.Equal(2, await Tool("x", "/bad", "/good").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("/good:x\n", Output(host, FileDescriptor.StdOut));
        Assert.Equal("grep: /bad: read error\n", Output(host, FileDescriptor.StdErr));
        Assert.Equal<FileDescriptor>([new(3), new(4)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("-s", false)]
    [InlineData("", true)]
    [InlineData("-q", true)]
    public async Task FailedPatternFileStopsBeforeCompilationAndLaterInputs(string option, bool closeThrows)
    {
        var silent = option == "-s";
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult("x\n"u8.ToArray(), ByteReadResult.Success(2, reachedEoF: false));
        host.EnqueueByteReadResult("[\n"u8.ToArray(),
            ByteReadResult.Failure(2, new OperationError("provider: read refused \r\n\n"), true));
        if (!silent)
            host.EnqueueAppendResult(DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        if (closeThrows)
            host.EnqueueCloseDescriptorException(new IOException("cleanup"));
        else
            host.EnqueueCloseDescriptor();

        Assert.Equal(2, await Tool(option.Length == 0
                ? ["-f", "./patterns", "-f", "later", "/input"]
                : [option, "-f", "./patterns", "-f", "later", "/input"])
            .ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(Output(host, FileDescriptor.StdOut));
        Assert.Equal(silent ? "" : "grep: ./patterns: provider: read refused \r\n\n", Output(host, FileDescriptor.StdErr));
        Assert.Equal<FileDescriptor>([new(3)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task OwnedInputPreservesExceptionsAndCancellation(bool patternFile, bool canceled)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueueOpenFileDescriptor(3);
        Exception original = canceled ? new OperationCanceledException() : new IOException("read failed");
        host.EnqueueReadTask(Task.FromException<ReadResult>(original));
        host.EnqueueCloseDescriptorException(new IOException("cleanup"));

        Assert.Same(original, await Record.ExceptionAsync(() =>
            Tool(patternFile ? ["-f", "patterns"] : ["x", "/input"]).ExecuteAsync(host, CancellationToken.None)));
        Assert.Equal<FileDescriptor>([new(3)], host.ClosedDescriptors);
        Assert.Empty(host.Appends);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task OutputClosureAndFailureStopBeforeFurtherReads(bool merged, bool writeFailure)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult("x\ny\n"u8.ToArray(), ByteReadResult.Failure(4, new OperationError("read error\n"), false));
        host.EnqueueAppendResult(writeFailure ? DescriptorWriteResult.Failure(new OperationError("Write failed\n")) : DescriptorWriteResult.Closed);
        if (!writeFailure && !merged)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(new CommandInvocation(
            "grep", [ShellValue.FromText("x")], ShellPath.Root, [], FileDescriptor.StdIn,
            FileDescriptor.StdOut, merged ? FileDescriptor.StdOut : FileDescriptor.StdErr)));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(!writeFailure && !merged ? 2 : 1, host.Appends.Count);
        Assert.Equal("x\n"u8.ToArray(), host.Appends[0].Content);
    }

    [Theory]
    [InlineData("-q")]
    [InlineData("-m1")]
    public async Task EarlyStopDoesNotRequestALaterFailure(string option)
    {
        var host = new TestOperationVisitor([]);
        host.EnqueueByteReadResult("x\n"u8.ToArray(), ByteReadResult.Success(2, reachedEoF: false));
        if (option == "-m1")
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        Assert.Equal(0, await Tool(option, "x").ExecuteAsync(host, CancellationToken.None));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClosedMergedDiagnosticStopsBeforeLaterFiles(bool writeFailure)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.ReadFailure);
        host.EnqueueAppendResult(writeFailure ? DescriptorWriteResult.Failure(new OperationError("Write failed\n")) : DescriptorWriteResult.Closed);
        host.EnqueueCloseDescriptor();
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(new CommandInvocation(
            "grep", [ShellValue.FromText("x"), ShellValue.FromText("/first"), ShellValue.FromText("/unopened")],
            ShellPath.Root, [], FileDescriptor.StdIn, FileDescriptor.StdOut, FileDescriptor.StdOut)));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("grep: /first: Bad file descriptor\n"u8.ToArray(), Assert.Single(host.Appends).Content);
        Assert.Equal<FileDescriptor>([new(3)], host.ClosedDescriptors);
    }

    private static Grep Tool(params string[] args) =>
        Assert.IsType<Grep>(SearchTestTools.ParseGrep(new CommandInvocation("grep", args.Select(ShellValue.FromText).ToArray(),
            ShellPath.Root, [], FileDescriptor.StdIn, FileDescriptor.StdOut, FileDescriptor.StdErr)));

    private static string Output(TestOperationVisitor host, FileDescriptor descriptor) =>
        Encoding.UTF8.GetString(host.Appends.Where(append => append.Descriptor == descriptor)
            .SelectMany(append => append.Content).ToArray());
}
