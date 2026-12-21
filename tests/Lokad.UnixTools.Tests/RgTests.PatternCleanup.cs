using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tools.Rg;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Rg_PatternReadFailureSurvivesFailedClose(bool silent, bool throwsOnClose)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.ReadFailure);
        if (!silent)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueCloseDescriptorTask(throwsOnClose
            ? Task.FromException(new IOException("close failed"))
            : Task.CompletedTask);
        var invocation = silent
            ? BuildInvocation("rg", "--no-messages", "-f", "patterns", "-f", "later", "/input")
            : BuildInvocation("rg", "-f", "patterns", "-f", "later", "/input");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(invocation));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
        if (silent)
            Assert.Empty(host.Appends);
        else
        {
            var error = Assert.Single(host.Appends);
            Assert.Equal(FileDescriptor.StdErr, error.Descriptor);
            Assert.Equal("rg: patterns: Bad file descriptor\n"u8.ToArray(), error.Content);
        }
    }

    [Fact]
    public async Task Rg_UnexpectedPatternReadFailureSurvivesCloseFailure()
    {
        var failure = new InvalidOperationException("unexpected read failure");
        var host = new TestOperationVisitor([]) { BeforeReadBytes = () => throw failure };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueCloseDescriptorTask(Task.FromException(new IOException("close failed")));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-f", "patterns")));

        Assert.Same(failure, await Record.ExceptionAsync(() => tool.ExecuteAsync(host, CancellationToken.None)));

        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
    }

    [Fact]
    public async Task Rg_PatternReadCancellationSurvivesCloseFailure()
    {
        using var cancellation = new CancellationTokenSource();
        var host = new TestOperationVisitor([]) { BeforeReadBytes = cancellation.Cancel };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueCloseDescriptorTask(Task.FromException(new IOException("close failed")));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-f", "patterns")));

        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => tool.ExecuteAsync(host, cancellation.Token));

        Assert.True(error.CancellationToken.IsCancellationRequested);
        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
    }

    [Fact]
    public async Task Rg_PatternLimitFailureSurvivesCloseFailure()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult(Enumerable.Repeat((byte)'\n', 4096).ToArray(),
            ByteReadResult.Success(4096, reachedEoF: false));
        host.EnqueueByteReadResult("\n"u8.ToArray(), ByteReadResult.Success(1, reachedEoF: true));
        host.EnqueueCloseDescriptorTask(Task.FromException(new IOException("close failed")));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-f", "patterns")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));

        var error = Assert.Single(host.Appends);
        Assert.Equal(FileDescriptor.StdErr, error.Descriptor);
        Assert.Equal("rg: patterns exceed the limit of 1MiB or 4096 patterns\n"u8.ToArray(), error.Content);
        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
    }

    [Fact]
    public async Task Rg_SuccessfulPatternReadDoesNotHideCloseFailure()
    {
        var failure = new IOException("close failed");
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult("x\n"u8.ToArray(), ByteReadResult.Success(2, reachedEoF: true));
        host.EnqueueCloseDescriptorTask(Task.FromException(failure));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-f", "patterns")));

        Assert.Same(failure, await Record.ExceptionAsync(() => tool.ExecuteAsync(host, CancellationToken.None)));

        Assert.Empty(host.Appends);
        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
    }
}
