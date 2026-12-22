using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed class SedOutputTests
{
    [Theory]
    [InlineData("-u")]
    [InlineData("--unbuffered")]
    public async Task UnbufferedQuitLeavesTheFollowingInputForTheNextReader(string flag)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("one\ntwo\n");
        Assert.Equal(0, await Tool(flag, "q").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("one\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, await Tool("s/two/remaining/").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("one\nremaining\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task UnbufferedPrintStopsBeforeReadingAgainWhenThePipeCloses()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueReadResult(ReadResult.Success("one\n"u8.ToArray(), [], false));
        host.EnqueueAppendResult(DescriptorWriteResult.Closed);
        Assert.Equal(0, await Tool("-un", "p;n;p").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("one\n"u8.ToArray(), Assert.Single(host.Appends).Content);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("$p", "c")]
    [InlineData("1,$p", "a\nb\nc")]
    [InlineData("n;p", "b\n")]
    [InlineData("N;p", "a\nb\n")]
    [InlineData("p", "a\nb\nc")]
    public async Task UnbufferedLookaheadIsDrivenByTheCurrentCommand(string script, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "a\n");
        host.AddFile("/b", "b\nc");
        Assert.Equal(0, await Tool("-uun", script, "a", "b").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("auto", 0)]
    [InlineData("auto", 23)]
    [InlineData("print", 0)]
    [InlineData("print", 23)]
    [InlineData("list", 0)]
    [InlineData("list", 23)]
    [InlineData("append", 0)]
    [InlineData("append", 23)]
    [InlineData("insert", 0)]
    [InlineData("insert", 23)]
    [InlineData("quit", 0)]
    [InlineData("quit", 23)]
    public async Task TerminalOutputStopsEveryPrintingModeBeforeFurtherInput(string mode, int status)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        var line = new string('x', 40000);
        var input = Utf8Text.Encode(line + "\nnext\n");
        host.EnqueueReadResult(ReadResult.Success(input, [40001], false));
        host.EnqueueAppendResult(status == 0 ? DescriptorWriteResult.Closed : DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        if (status != 0)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = mode switch
        {
            "auto" => Tool(""),
            "print" => Tool("-n", "p"),
            "list" => Tool("-n", "l"),
            "append" => Tool("-n", "a " + line),
            "insert" => Tool("-n", "i " + line),
            "quit" => Tool("q7"),
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };

        Assert.Equal(status != 0 ? 1 : mode == "quit" ? 7 : 0,
            await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Single(host.Appends, append => append.Descriptor == FileDescriptor.StdOut);
        Assert.Equal(status == 0 ? "" : "sed: Write failed\n", Output(host, FileDescriptor.StdErr));
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(0, "")]
    [InlineData(23, "")]
    [InlineData(0, "/never/N")]
    [InlineData(23, "/never/N")]
    [InlineData(0, "2,$p;/never/N")]
    [InlineData(23, "2,$p;/never/N")]
    public async Task BufferedTerminalOutputDoesNotOpenTheNextFile(int status, string script)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueReadResult(ReadResult.Success("x\n"u8.ToArray(), [], true));
        host.EnqueueCloseDescriptor();
        host.EnqueueAppendResult(status == 0 ? DescriptorWriteResult.Closed : DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        if (status != 0)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(status == 0 ? 0 : 1, await Tool(script, "/first", "/unopened")
            .ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("x\n", Output(host, FileDescriptor.StdOut));
        Assert.Equal(new FileDescriptor[] { 3 }, host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 23)]
    [InlineData(true, 0)]
    [InlineData(true, 23)]
    public async Task FailedFlushDoesNotAppendTheFollowingRecord(bool largeFollowingRecord, int status)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        var first = new string('x', 32760) + "\n";
        var next = new string('y', largeFollowingRecord ? 40000 : 10) + "\n";
        host.EnqueueReadResult(ReadResult.Success(Utf8Text.Encode(first + next + "later\n"),
            [first.Length, first.Length + next.Length], false));
        host.EnqueueAppendResult(status == 0 ? DescriptorWriteResult.Closed : DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        if (status != 0)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(status == 0 ? 0 : 1, await Tool("").ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(first, Output(host, FileDescriptor.StdOut));
        Assert.Single(host.Appends, append => append.Descriptor == FileDescriptor.StdOut);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(23)]
    public async Task HelpObservesOutputFailure(int status)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueAppendResult(status == 0 ? DescriptorWriteResult.Closed : DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        if (status != 0)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(status == 0 ? 0 : 1, await Tool("--help").ExecuteAsync(host, CancellationToken.None));

        Assert.StartsWith("Usage: sed", Output(host, FileDescriptor.StdOut));
        Assert.Equal(status == 0 ? "" : "sed: Write failed\n", Output(host, FileDescriptor.StdErr));
        Assert.Empty(host.ClosedDescriptors);
    }

    [Fact]
    public async Task NormalClosurePreservesAnEarlierPathError()
    {
        var host = new MockFileSystem { AppendRemainsOpen = false };
        host.AddFile("/first", "x\n");
        host.AddFile("/unread", "y\n");

        Assert.Equal(2, await Tool("", "/missing", "/first", "/unread")
            .ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("x\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(23)]
    public async Task OnlyOutputFailureTakesPriorityOverOwnedCloseException(int status)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        var closeFailure = new IOException("close failed");
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueReadResult(ReadResult.Success("x\n"u8.ToArray(), [], true));
        host.EnqueueCloseDescriptorTask(Task.FromException(closeFailure));
        host.EnqueueAppendResult(status == 0 ? DescriptorWriteResult.Closed : DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        if (status != 0)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Tool("", "/input");

        if (status == 0)
            Assert.Same(closeFailure, await Assert.ThrowsAsync<IOException>(
                () => tool.ExecuteAsync(host, CancellationToken.None)));
        else
        {
            Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
            Assert.Equal("sed: Write failed\n", Output(host, FileDescriptor.StdErr));
        }
        Assert.Equal(new FileDescriptor[] { 3 }, host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TerminalTemporaryOutputIsNotInstalledAndLaterFilesStillRun(bool failure)
    {
        var host = new MockFileSystem();
        host.AddFile("/first", "x\n");
        host.AddFile("/first.bak", "previous backup\n");
        host.AddFile("/next", "x\n");
        host.BeforeRead = () =>
        {
            host.AppendRemainsOpen = failure || host.ReadCallCount != 1;
            host.FailOpenFileAppends = failure && host.ReadCallCount == 1;
        };

        Assert.Equal(1, await Tool("-i.bak", "s/x/y/", "/first", "/next")
            .ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("x\n", host.ReadFile("/first"));
        Assert.Equal("previous backup\n", host.ReadFile("/first.bak"));
        Assert.Equal("y\n", host.ReadFile("/next"));
        Assert.Equal("x\n", host.ReadFile("/next.bak"));
        Assert.False(host.FileExists("/first.sed-tmp"));
        Assert.False(host.FileExists("/next.sed-tmp"));
        Assert.Equal(failure ? "sed: /first.sed-tmp: Write failed\n" : "sed: /first.sed-tmp: write error\n",
            host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    private static Sed Tool(params string[] args) =>
        Assert.IsType<Sed>(SedTestTool.TryParse(new CommandInvocation("sed", args.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

    private static string Output(TestOperationVisitor host, FileDescriptor descriptor) =>
        Utf8Text.Decode(host.Appends.Where(append => append.Descriptor == descriptor)
            .SelectMany(append => append.Content).ToArray());
}
