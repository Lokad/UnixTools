using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tests;

public sealed class StreamSchedulingTests
{
    [Theory]
    [InlineData("cut", "-c1")]
    [InlineData("tail", "-n1")]
    public async Task CancellationDuringReadReleasesTheOwnedInput(string command, string option)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new TaskCompletionSource<DescriptorReadBuffer>(TaskCreationOptions.RunContinuationsAsynchronously);
        var budget = new MemoryGovernor(4 * 1024 * 1024);
        var host = new TestOperationVisitor([])
        {
            RecordAppends = true,
            MemoryBudget = budget,
            ReadOverride = token =>
            {
                started.TrySetResult();
                return new ValueTask<DescriptorReadBuffer>(pending.Task.WaitAsync(token));
            }
        };
        host.EnqueueOpenFileDescriptor(42);
        host.EnqueueCloseDescriptor();
        var tool = UnixToolRegistry.All.Factories[command](BuildInvocation(command, option, "input"));
        using var cancel = new CancellationTokenSource();
        var run = tool.ExecuteAsync(host, cancel.Token);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(10));
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.Equal([new FileDescriptor(42)], host.ClosedDescriptors);
            Assert.Empty(host.Appends);
            Assert.Equal(0, budget.ReservedBytes);
        }
        finally
        {
            pending.TrySetCanceled();
        }
    }

    [Theory]
    [InlineData("cut", "-c1", "a\nc\n")]
    [InlineData("tail", "-n1", "cd\n")]
    public async Task WaitsForTheReadAndForTheFinalWrite(string command, string option, string expected)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var writing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var read = new TaskCompletionSource<ReadResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var write = new TaskCompletionSource<DescriptorWriteResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var budget = new MemoryGovernor(4 * 1024 * 1024);
        var host = new TestOperationVisitor([])
        {
            RecordAppends = true,
            MemoryBudget = budget,
            BeforeReadBytes = () => started.TrySetResult(),
            BeforeAppend = (_, _) => writing.TrySetResult()
        };
        host.EnqueueReadTask(read.Task);
        host.EnqueueAppendTask(write.Task);
        var tool = UnixToolRegistry.All.Factories[command](BuildInvocation(command, option));
        using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var run = tool.ExecuteAsync(host, guard.Token);
        try
        {
            await started.Task.WaitAsync(guard.Token);
            Assert.False(run.IsCompleted);
            Assert.Empty(host.Appends);
            read.SetResult(ReadResult.Success("ab\ncd\n"u8.ToArray(), [3], reachedEoF: true));
            await writing.Task.WaitAsync(guard.Token);
            Assert.False(run.IsCompleted);
            var output = Assert.Single(host.Appends);
            Assert.Equal(FileDescriptor.StdOut, output.Descriptor);
            Assert.Equal(expected, System.Text.Encoding.UTF8.GetString(output.Content));
            write.SetResult(DescriptorWriteResult.Open);
            Assert.Equal(0, await run.WaitAsync(guard.Token));
            Assert.Empty(host.ClosedDescriptors);
            Assert.Equal(0, budget.ReservedBytes);
        }
        finally
        {
            read.TrySetCanceled();
            write.TrySetCanceled();
        }
    }
}
