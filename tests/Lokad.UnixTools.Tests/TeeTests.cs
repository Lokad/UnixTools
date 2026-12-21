using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class TeeTests
{
    [Theory]
    [InlineData("tee", true)]
    [InlineData("/usr/bin/tee", true)]
    [InlineData("/missing/tee", false)]
    [InlineData("not-tee", false)]
    public void TryParse_RecognizesOnlySupportedNames(string name, bool supported)
    {
        var tool = Tee.TryParse(new CommandInvocation(name, [], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null));

        if (supported)
            Assert.IsType<Tee>(tool);
        else
            Assert.Null(tool);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tee_PreservesBytesAndDetailReturnedWithReadFailure(bool reachedEoF)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult("one"u8.ToArray(), ByteReadResult.Failure(3, new OperationError("provider detail\r \n\n"), reachedEoF));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueCloseDescriptor();
        var tool = ParseTee(["/copy"], FileDescriptor.StdErr);

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal(3, host.Appends.Count);
        Assert.Equal(FileDescriptor.StdOut, host.Appends[0].Descriptor);
        Assert.Equal("one"u8.ToArray(), host.Appends[0].Content);
        Assert.Equal(new FileDescriptor(3), host.Appends[1].Descriptor);
        Assert.Equal("one"u8.ToArray(), host.Appends[1].Content);
        Assert.Equal(FileDescriptor.StdErr, host.Appends[2].Descriptor);
        Assert.Equal("tee: provider detail\r \n\n"u8.ToArray(), host.Appends[2].Content);
        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tee_ContinuesOtherOutputsAfterDestinationStops(bool failed)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueOpenFileDescriptor(4);
        host.EnqueueByteReadResult("one"u8.ToArray(), ByteReadResult.Success(3, reachedEoF: false));
        host.EnqueueByteReadResult("two"u8.ToArray(), ByteReadResult.Success(3, reachedEoF: true));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(failed
            ? DescriptorWriteResult.Failure(new OperationError("provider write detail\r \n\n"))
            : DescriptorWriteResult.Closed);
        if (failed)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueCloseDescriptor();
        host.EnqueueCloseDescriptor();
        var tool = Assert.IsType<Tee>(Tee.TryParse(new CommandInvocation("tee", [ShellValue.FromText("/bad"), ShellValue.FromText("/good")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(failed ? 1 : 0, exitCode);
        Assert.Equal([new FileDescriptor(3), new FileDescriptor(4)], host.ClosedDescriptors);
        Assert.Equal(failed ? 6 : 5, host.Appends.Count);
        var diagnostics = host.Appends.Where(append => append.Descriptor == FileDescriptor.StdErr);
        if (failed)
            Assert.Equal("tee: /bad: provider write detail\r \n\n"u8.ToArray(), Assert.Single(diagnostics).Content);
        else
            Assert.Empty(diagnostics);
        Assert.Single(host.Appends, append => append.Descriptor == new FileDescriptor(3));
        Assert.Equal("onetwo"u8.ToArray(), host.Appends.Where(append => append.Descriptor == new FileDescriptor(4))
            .SelectMany(append => append.Content).ToArray());
        Assert.Equal("onetwo"u8.ToArray(), host.Appends.Where(append => append.Descriptor == FileDescriptor.StdOut)
            .SelectMany(append => append.Content).ToArray());
    }

    [Fact]
    public async Task Tee_PreservesCancellationAndClosesOtherOutputsWhenCloseThrows()
    {
        using var cancellation = new CancellationTokenSource();
        var host = new TestOperationVisitor([])
        {
            BeforeReadBytes = cancellation.Cancel,
            RecordAppends = true
        };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueOpenFileDescriptor(4);
        host.EnqueueCloseDescriptorTask(Task.FromException(new IOException("close failed")));
        host.EnqueueCloseDescriptor();
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Tee>(Tee.TryParse(new CommandInvocation("tee", [ShellValue.FromText("/bad"), ShellValue.FromText("/good")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await tool.ExecuteAsync(host, cancellation.Token));

        Assert.Equal([new FileDescriptor(3), new FileDescriptor(4)], host.ClosedDescriptors);
        Assert.Equal("tee: /bad: close error\n"u8.ToArray(), Assert.Single(host.Appends).Content);
    }

    [Fact]
    public async Task Tee_ClosesOutputDescriptorAfterCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var host = new TestOperationVisitor([])
        {
            BeforeReadBytes = cancellation.Cancel
        };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueCloseDescriptor();
        var tool = Assert.IsType<Tee>(Tee.TryParse(new CommandInvocation("tee", [ShellValue.FromText("/copy")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await tool.ExecuteAsync(host, cancellation.Token));

        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
    }

    [Fact]
    public async Task Tee_PreservesCancellationWhenOutputCloseFails()
    {
        using var cancellation = new CancellationTokenSource();
        var host = new TestOperationVisitor([])
        {
            BeforeReadBytes = cancellation.Cancel,
            RecordAppends = true
        };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueCloseDescriptorException(new IOException("close failed"));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Tee>(Tee.TryParse(new CommandInvocation("tee", [ShellValue.FromText("/copy")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await tool.ExecuteAsync(host, cancellation.Token));

        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
    }

    [Fact]
    public async Task Tee_ReturnsFailureAfterInputReadError()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult(
            ReadOnlyMemory<byte>.Empty,
            ByteReadResult.Failure(0, error: new OperationError("read error\n"), reachedEoF: false));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Tee>(Tee.TryParse(new CommandInvocation("tee", [], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(1, exitCode);
        var error = Assert.Single(host.Appends);
        Assert.Equal(FileDescriptor.StdErr, error.Descriptor);
        Assert.Equal("tee: read error\n"u8.ToArray(), error.Content);
    }

    [Fact]
    public async Task Tee_ReportsStandardOutputWriteError()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult(
            "one\n"u8.ToArray(),
            ByteReadResult.Success("one\n"u8.Length, reachedEoF: true));
        host.EnqueueAppendResult(DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Tee>(Tee.TryParse(new CommandInvocation("tee", [], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal(2, host.Appends.Count);
        Assert.Equal(FileDescriptor.StdOut, host.Appends[0].Descriptor);
        Assert.Equal("one\n"u8.ToArray(), host.Appends[0].Content);
        Assert.Equal(FileDescriptor.StdErr, host.Appends[1].Descriptor);
        Assert.Equal("tee: standard output: Write failed\n"u8.ToArray(), host.Appends[1].Content);
    }

    [Fact]
    public async Task Tee_PropagatesOutputCloseFailure()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult(
            "one\n"u8.ToArray(),
            ByteReadResult.Success("one\n"u8.Length, reachedEoF: true));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueCloseDescriptorException(new IOException("close failed"));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Tee>(Tee.TryParse(new CommandInvocation("tee", [ShellValue.FromText("/copy")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var failure = await Assert.ThrowsAsync<IOException>(() => tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("close failed", failure.Message);
        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
        Assert.Equal(FileDescriptor.StdErr, host.Appends[2].Descriptor);
        Assert.Equal("tee: /copy: close error\n"u8.ToArray(), host.Appends[2].Content);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tee_StopsReadingWhenLastDestinationStopsIncludingRepeatedAppendOperands(bool failed)
    {
        var reads = 0;
        var host = new TestOperationVisitor([]) { RecordAppends = true, BeforeReadBytes = () => reads++ };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult("one"u8.ToArray(), ByteReadResult.Success(3, reachedEoF: false));
        host.EnqueueByteReadResult("two"u8.ToArray(), ByteReadResult.Success(3, reachedEoF: false));
        host.EnqueueAppendResult(DescriptorWriteResult.Closed);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(failed ? DescriptorWriteResult.WriteFailure : DescriptorWriteResult.Closed);
        if (failed)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueCloseDescriptor();
        var tool = ParseTee(["-a", "/copy", "/copy"], FileDescriptor.StdErr);

        Assert.Equal(failed ? 1 : 0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(2, reads);
        Assert.Single(host.WritableOpenRequests);
        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
        Assert.Single(host.Appends, append => append.Descriptor == FileDescriptor.StdOut);
        Assert.Equal("oneonetwo"u8.ToArray(), host.Appends.Where(append => append.Descriptor == new FileDescriptor(3))
            .SelectMany(append => append.Content).ToArray());
        Assert.Equal(failed ? 5 : 4, host.Appends.Count);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Tee_StopsReadingWhenStandardOutputStops(bool merged, bool failed)
    {
        var reads = 0;
        var host = new TestOperationVisitor([]) { RecordAppends = true, BeforeReadBytes = () => reads++ };
        host.EnqueueByteReadResult("one"u8.ToArray(), ByteReadResult.Success(3, reachedEoF: false));
        host.EnqueueAppendResult(failed ? DescriptorWriteResult.WriteFailure : DescriptorWriteResult.Closed);
        if (failed && !merged)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = ParseTee([], merged ? FileDescriptor.StdOut : FileDescriptor.StdErr);

        Assert.Equal(failed ? 1 : 0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(1, reads);
        Assert.Equal(failed && !merged ? 2 : 1, host.Appends.Count);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Tee_StoppedOpenDiagnosticsOnlyStopAliasedOutput(bool merged, bool hasFile)
    {
        var reads = 0;
        var host = new TestOperationVisitor([]) { RecordAppends = true, BeforeReadBytes = () => reads++ };
        host.EnqueueFileOpenResult(FileOpenResult.Failed(new OperationError("open detail\r \n\n")));
        host.EnqueueFileOpenResult(FileOpenResult.Failed(OperationError.BadFileDescriptor));
        host.EnqueueAppendResult(DescriptorWriteResult.Closed);
        if (!merged || hasFile)
            host.EnqueueByteReadResult("one"u8.ToArray(), ByteReadResult.Success(3, reachedEoF: true));
        if (!merged)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        if (hasFile)
        {
            host.EnqueueOpenFileDescriptor(3);
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
            host.EnqueueCloseDescriptor();
        }
        var standardError = merged ? FileDescriptor.StdOut : FileDescriptor.StdErr;
        var tool = ParseTee(hasFile ? ["./bad", "./also-bad", "/copy"] : ["./bad", "./also-bad"], standardError);

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(!merged || hasFile ? 1 : 0, reads);
        Assert.Equal(standardError, host.Appends[0].Descriptor);
        Assert.Equal("tee: ./bad: open detail\r \n\n"u8.ToArray(), host.Appends[0].Content);
        Assert.Equal(1 + (merged ? 0 : 1) + (hasFile ? 1 : 0), host.Appends.Count);
        if (!merged)
            Assert.Equal(FileDescriptor.StdOut, host.Appends[1].Descriptor);
        if (hasFile)
            Assert.Equal(new FileDescriptor(3), host.Appends[^1].Descriptor);
        Assert.Equal(hasFile ? [new FileDescriptor(3)] : [], host.ClosedDescriptors);
    }

    [Fact]
    public async Task Tee_StoppedMergedDiagnosticsAreNotRetriedDuringCopyingOrCleanup()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueOpenFileDescriptor(4);
        host.EnqueueByteReadResult("one"u8.ToArray(), ByteReadResult.Success(3, reachedEoF: false));
        host.EnqueueByteReadResult("two"u8.ToArray(), ByteReadResult.Failure(3, OperationError.BadFileDescriptor, reachedEoF: false));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.WriteFailure);
        host.EnqueueAppendResult(DescriptorWriteResult.Closed);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var closeError = new IOException("close failed");
        host.EnqueueCloseDescriptorException(closeError);
        host.EnqueueCloseDescriptor();
        var tool = ParseTee(["/bad", "/good"], FileDescriptor.StdOut);

        Assert.Same(closeError, await Assert.ThrowsAsync<IOException>(() => tool.ExecuteAsync(host, CancellationToken.None)));

        Assert.Equal([new FileDescriptor(3), new FileDescriptor(4)], host.ClosedDescriptors);
        Assert.Equal(5, host.Appends.Count);
        Assert.Equal("one"u8.ToArray(), host.Appends[0].Content);
        Assert.Equal("tee: /bad: Bad file descriptor\n"u8.ToArray(), host.Appends[2].Content);
        Assert.Equal("onetwo"u8.ToArray(), host.Appends.Where(append => append.Descriptor == new FileDescriptor(4))
            .SelectMany(append => append.Content).ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tee_PreservesFirstCloseFailureAcrossExpectedAndThrownErrors(bool exceptionFirst)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueOpenFileDescriptor(4);
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.EndOfFile);
        var unexpected = new InvalidOperationException("unexpected cleanup failure");
        if (exceptionFirst)
            host.EnqueueCloseDescriptorException(unexpected);
        host.EnqueueCloseDescriptorResult(new OperationError("publication failed\n"));
        if (!exceptionFirst)
            host.EnqueueCloseDescriptorException(unexpected);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = ParseTee(["/a", "/b"], FileDescriptor.StdErr);

        if (exceptionFirst)
            Assert.Same(unexpected, await Record.ExceptionAsync(() => tool.ExecuteAsync(host, CancellationToken.None)));
        else
            Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal([new FileDescriptor(3), new FileDescriptor(4)], host.ClosedDescriptors);
        Assert.Equal(exceptionFirst ? "tee: /b: publication failed\n"u8.ToArray() : "tee: /a: publication failed\n"u8.ToArray(),
            host.Appends[exceptionFirst ? 1 : 0].Content);
    }

    [Theory]
    [InlineData("-pp", false, false)]
    [InlineData("--output-error", false, false)]
    [InlineData("--output-error=warn-nopipe", false, false)]
    [InlineData("--output-error=warn", true, false)]
    [InlineData("--output-error=exit-n", false, false)]
    [InlineData("--output-error=exit", true, true)]
    [InlineData("-p --output-error=exit", true, true)]
    [InlineData("--output-error=exit -p", false, false)]
    public async Task SelectedModeDistinguishesDownstreamClosure(string options, bool diagnose, bool stop)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(7);
        host.EnqueueByteReadResult("one"u8.ToArray(), ByteReadResult.Success(3, reachedEoF: false));
        if (!stop)
            host.EnqueueByteReadResult("two"u8.ToArray(), ByteReadResult.Success(3, reachedEoF: true));
        host.EnqueueAppendResult(DescriptorWriteResult.Closed);
        if (diagnose)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        if (!stop)
        {
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        }
        host.EnqueueCloseDescriptor();
        var tool = ParseTee([.. options.Split(' '), "/copy"], FileDescriptor.StdErr);
        Assert.Equal(diagnose ? 1 : 0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(new FileDescriptor(7), Assert.Single(host.ClosedDescriptors));
        Assert.Single(host.Appends, a => a.Descriptor == FileDescriptor.StdOut);
        Assert.Equal(stop ? [] : "onetwo"u8.ToArray(), host.Appends.Where(a => a.Descriptor == new FileDescriptor(7))
            .SelectMany(a => a.Content).ToArray());
        var diagnostics = host.Appends.Where(a => a.Descriptor == FileDescriptor.StdErr);
        if (diagnose)
            Assert.Equal("tee: standard output: Broken pipe\n"u8.ToArray(), Assert.Single(diagnostics).Content);
        else
            Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData("-p", false)]
    [InlineData("--output-error=warn", false)]
    [InlineData("--output-error=exit", true)]
    [InlineData("--output-error=exit-nopipe", true)]
    public async Task FileFailureStopsOnlyExitModesAndClosesAllDestinations(string option, bool stop)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueOpenFileDescriptor(4);
        host.EnqueueByteReadResult("ok"u8.ToArray(), ByteReadResult.Success(2, reachedEoF: true));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Failure(new OperationError("full\n")));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        if (!stop)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueCloseDescriptor();
        host.EnqueueCloseDescriptor();
        var tool = ParseTee([option, "/bad", "/last"], FileDescriptor.StdErr);
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal<FileDescriptor>([new(3), new(4)], host.ClosedDescriptors);
        Assert.Equal("tee: /bad: full\n"u8.ToArray(), Assert.Single(host.Appends, a => a.Descriptor == FileDescriptor.StdErr).Content);
        Assert.Equal(!stop, host.Appends.Any(a => a.Descriptor == new FileDescriptor(4)));
    }

    [Theory]
    [InlineData("--output-error=exit")]
    [InlineData("--output-error=exit-nopipe")]
    public async Task FatalOpenFailureClosesPreviousFilesAndSkipsLaterOnes(string option)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("unread");
        var tool = ParseTee([option, "/first", "/missing/child", "/last"], FileDescriptor.StdErr);
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("/missing/child", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.ReadCallCount);
        Assert.Equal(0, host.OpenFileCount);
        Assert.Empty(host.ReadFileBytes("/first"));
        Assert.False(host.FileExists("/last"));
    }

    [Theory]
    [InlineData("--output-error=bad")]
    [InlineData("--output-error=w")]
    [InlineData("--output-error=")]
    [InlineData("--append=true")]
    public async Task InvalidModeCannotBeMaskedByLaterOptions(string option)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsType<Error>(Tee.TryParse(new CommandInvocation("tee",
            [ShellValue.FromText(option), ShellValue.FromText("-p"), ShellValue.FromText("out")],
            ShellPath.Root, [], null, null, null)));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(0, host.ReadCallCount);
        Assert.NotEmpty(host.GetOutput(FileDescriptor.StdErr));
    }

    private static Tee ParseTee(string[] arguments, FileDescriptor standardError) =>
        Assert.IsType<Tee>(Tee.TryParse(new CommandInvocation("tee", arguments.Select(ShellValue.FromText).ToArray(),
            ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: standardError)));
}
