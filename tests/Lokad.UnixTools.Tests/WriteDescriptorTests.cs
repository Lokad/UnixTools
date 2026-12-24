using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tree;

namespace Lokad.UnixTools.Tests;

public sealed class WriteDescriptorTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationPreservesTheWriterUntilOneSuccessfulClose(bool pipe)
    {
        var budget = new MemoryGovernor(128 * 1024);
        var token = CancellationToken.None;
        var canceled = new CancellationToken(true);
        var pair = pipe ? PipeDescriptorPair.Create(token, null, budget) : Capture(budget, 8);
        var writer = pair.Write;
        var bytes = new byte[] { 0, 0xff };
        await Assert.ThrowsAsync<InvalidOperationException>(async () => await writer.GetFinalValue(token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await writer.WriteAsync(bytes, canceled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await writer.CloseAsync(canceled));
        Assert.Equal(DescriptorWriteResult.Open, await writer.WriteAsync(bytes, token));
        Assert.True(await writer.CloseAsync(token));
        Assert.False(await writer.CloseAsync(token));
        Assert.Equal(DescriptorWriteResult.WriteFailure, await writer.WriteAsync(bytes, token));
        Assert.Equal(FileContentSource.None, await writer.GetFinalValue(token));

        using (var read = await pair.Read.ReadAsync(DescriptorReadRequest.UpTo(8), token))
        {
            Assert.Equal(bytes, read.Content.ToArray());
            read.Consume(bytes.Length);
        }
        Assert.True(await pair.Read.CloseAsync(token));
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public async Task CaptureDiscardsOnlyTheExcessAndKeepsAcceptingWrites()
    {
        var budget = new MemoryGovernor(1024);
        var pair = Capture(budget, 3);
        var writer = Assert.IsType<AccumulatorWriteDescriptor>(pair.Write);
        var token = CancellationToken.None;
        Assert.Equal(DescriptorWriteResult.Open, await writer.WriteAsync("ab"u8.ToArray(), token));
        Assert.False(writer.IsTruncated);
        Assert.Equal(DescriptorWriteResult.Open, await writer.WriteAsync("cd"u8.ToArray(), token));
        Assert.True(writer.IsTruncated);
        Assert.Equal(DescriptorWriteResult.Open, await writer.WriteAsync("e"u8.ToArray(), token));
        Assert.True(await writer.CloseAsync(token));
        using (var read = await pair.Read.ReadAsync(DescriptorReadRequest.UpTo(8), token))
            Assert.Equal("abc"u8.ToArray(), read.Content.ToArray());
        Assert.True(await pair.Read.CloseAsync(token));
        Assert.Equal(0, budget.ReservedBytes);
    }

    private static PipeDescriptorPair Capture(MemoryGovernor budget, int limit)
    {
        var buffer = new AccumulatorBuffer(limit, budget);
        return new PipeDescriptorPair(new AccumulatorReadDescriptor(buffer), new AccumulatorWriteDescriptor(buffer));
    }
}
