using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tests;

public sealed class PipeBackpressureTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FullQueueReleasesBlockedWriteAndStorage(bool cancel)
    {
        var budget = new MemoryGovernor(128 * 1024);
        var pipe = new PipeBuffer(CancellationToken.None, null, budget);
        using var operation = new CancellationTokenSource();
        try
        {
            Assert.Equal(DescriptorWriteResult.Open, await pipe.WriteAsync(new byte[64 * 1024], operation.Token));
            var write = pipe.WriteAsync(new byte[1], operation.Token).AsTask();
            Assert.False(write.IsCompleted);
            if (cancel)
            {
                operation.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => write);
            }
            else
            {
                pipe.CloseReader();
                Assert.Equal(DescriptorWriteResult.Closed, await write);
            }
        }
        finally
        {
            pipe.CloseReader();
            pipe.CloseWriter();
        }
        Assert.Equal(0, budget.ReservedBytes);
    }
}
