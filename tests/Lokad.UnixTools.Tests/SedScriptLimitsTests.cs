using System.Text;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class SedScriptLimitsTests
{
    [Theory]
    [InlineData("commands")]
    [InlineData("groups")]
    public async Task ScriptComplexityIsRejectedBeforeInPlaceEdits(string kind)
    {
        var script = kind switch
        {
            "commands" => string.Concat(Enumerable.Repeat("p;", SedScriptBudget.MaximumNodes + 1)),
            "groups" => string.Concat(Enumerable.Repeat("{};", SedScriptBudget.MaximumNodes + 1)),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        var host = new MockFileSystem();
        host.AddFile("/script", script);
        host.AddFile("/data", "original\n");
        host.AddFile("/data.bak", "existing backup\n");

        var code = await Tool("-i.bak", "-f", "/script", "/data").ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(2, code);
        Assert.Contains("script parsing limit exceeded", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("original\n", host.ReadFile("/data"));
        Assert.Equal("existing backup\n", host.ReadFile("/data.bak"));
        Assert.False(host.FileExists("/data.sed-tmp"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NodeAllowanceIsSharedAcrossExpressionsAndRepeatedScriptFiles(bool exceed)
    {
        var host = new MockFileSystem();
        var half = string.Concat(Enumerable.Repeat("p;", SedScriptBudget.MaximumNodes / 2));
        host.AddFile("/script", half);

        var code = await Tool("-e", exceed ? "p" : "", "-f", "/script", "-f", "/script")
            .ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(exceed ? 2 : 0, code);
        if (exceed)
            Assert.Contains("script parsing limit exceeded", host.GetOutput(FileDescriptor.StdErr));
        else
            Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScriptBytesAreCountedAsUtf8AcrossInlineAndFileSources(bool exceed)
    {
        var host = new MockFileSystem();
        // A multibyte label makes the byte and character counts differ.
        var inline = ":" + new string('\u754c', 512 * 1024);
        var remaining = SedScriptBudget.MaximumScriptBytes - Encoding.UTF8.GetByteCount(inline);
        host.AddFile("/script", new string(' ', remaining - 1 + (exceed ? 1 : 0)));
        host.AddFile("/data", "kept\n");

        var code = await Tool("-n", "-e", inline, "-f", "/script", "-e", "p", "/data")
            .ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(exceed ? 2 : 0, code);
        Assert.Equal(exceed ? "" : "kept\n", host.GetOutput(FileDescriptor.StdOut));
        if (exceed)
            Assert.Contains("scripts exceed the 4 MiB limit", host.GetOutput(FileDescriptor.StdErr));
        else
            Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task OversizedScriptLineUsesBoundedReadsAndStopsAtTheLimit()
    {
        var host = new MockFileSystem();
        host.AddFile("/script", new string(' ', SedScriptBudget.MaximumScriptBytes + 100));
        var requestedBytes = 0;
        host.BeforeReadBuffer = buffer =>
        {
            Assert.InRange(buffer, 1, 8192);
            requestedBytes += buffer;
        };

        var code = await Tool("-f", "/script").ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(2, code);
        Assert.Contains("scripts exceed the 4 MiB limit", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(SedScriptBudget.MaximumScriptBytes + 1, requestedBytes);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task CanceledScriptReadClosesItsDescriptor()
    {
        using var cancellation = new CancellationTokenSource();
        var host = new MockFileSystem();
        host.AddFile("/script", "p");
        host.BeforeRead = cancellation.Cancel;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Tool("-f", "/script").ExecuteAsync(host, cancellation.Token));

        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedScriptReadDoesNotExecuteThePartialScript(bool failedPayload)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        if (failedPayload)
            host.EnqueueByteReadResult("p;"u8.ToArray(), ByteReadResult.Failure(2, new OperationError("read error\n"), true));
        else
        {
            host.EnqueueByteReadResult("p;"u8.ToArray(), ByteReadResult.Success(2, reachedEoF: false));
            host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.ReadFailure);
        }
        host.EnqueueCloseDescriptor();
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(2, await Tool("-f", "/script", "/unopened").ExecuteAsync(host, CancellationToken.None));

        var diagnostic = Assert.Single(host.Appends);
        Assert.Equal(FileDescriptor.StdErr, diagnostic.Descriptor);
        Assert.Equal(failedPayload ? "sed: /script: read error\n" : "sed: /script: Bad file descriptor\n",
            Encoding.UTF8.GetString(diagnostic.Content));
        Assert.Equal(new FileDescriptor[] { 3 }, host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScriptFailureSurvivesFailedCleanup(bool oversized)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        if (oversized)
            host.EnqueueByteReadResult("x"u8.ToArray(), ByteReadResult.Success(1, reachedEoF: true));
        else
            host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.ReadFailure);
        host.EnqueueCloseDescriptorException(new IOException("cleanup failed"));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = oversized
            ? Tool("-e", new string(' ', SedScriptBudget.MaximumScriptBytes), "-f", "/script")
            : Tool("-f", "/script");

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));

        var diagnostic = Assert.Single(host.Appends);
        Assert.Equal(FileDescriptor.StdErr, diagnostic.Descriptor);
        Assert.Equal(oversized ? "sed: scripts exceed the 4 MiB limit\n" : "sed: /script: Bad file descriptor\n",
            Encoding.UTF8.GetString(diagnostic.Content));
        Assert.Equal(new FileDescriptor[] { 3 }, host.ClosedDescriptors);
    }

    [Fact]
    public async Task SuccessfulScriptReadStillReportsCleanupFailure()
    {
        var host = new TestOperationVisitor([]);
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult("p"u8.ToArray(), ByteReadResult.Success(1, reachedEoF: true));
        var failure = new IOException("cleanup failed");
        host.EnqueueCloseDescriptorException(failure);

        var actual = await Assert.ThrowsAsync<IOException>(() =>
            Tool("-f", "/script").ExecuteAsync(host, CancellationToken.None));

        Assert.Same(failure, actual);
        Assert.Equal(new FileDescriptor[] { 3 }, host.ClosedDescriptors);
    }

    private static Sed Tool(params string[] arguments) =>
        Assert.IsType<Sed>(SedTestTool.TryParse(new CommandInvocation("sed", arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [],
            stdIn: null, stdOut: null, stdErr: null)));
}
