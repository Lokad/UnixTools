using Lokad.ContentAddr.Memory;

namespace Lokad.UnixTools.Benchmarks.Tests;

public sealed class OutputStoreTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(3, 0)]
    [InlineData(1024, 0)]
    [InlineData(1024, 1)]
    public async Task PublicationOwnsTheExactWrittenBytes(int first, int second)
    {
        var store = new OutputStore();
        var data = Enumerable.Range(0, first + second).Select(i => (byte)i).ToArray();
        using var reference = new MemoryStore().StartWriting();
        await reference.WriteAsync(data, CancellationToken.None);
        var expected = await reference.CommitAsync(CancellationToken.None);
        var original = data.ToArray();
        using (var writer = store.StartWriting())
        {
            await writer.WriteAsync(data.AsMemory(0, first), CancellationToken.None);
            await writer.WriteAsync(data.AsMemory(first), CancellationToken.None);
            Array.Clear(data);
            Assert.False(await store[expected.Hash].ExistsAsync(CancellationToken.None));
            var written = await writer.CommitAsync(CancellationToken.None);
            Assert.Equal(expected.Hash, written.Hash);
            Assert.Equal(original.Length, written.Size);
        }
        using var stream = await store[expected.Hash].OpenAsync(CancellationToken.None);
        Assert.False(stream.CanWrite);
        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy);
        Assert.Equal(original, copy.ToArray());
    }

    [Fact]
    public async Task CancelledPublicationLeavesTheBlobUnavailable()
    {
        var store = new OutputStore();
        using var writer = store.StartWriting();
        using var reference = new MemoryStore().StartWriting();
        var bytes = "pending"u8.ToArray();
        await writer.WriteAsync(bytes, CancellationToken.None);
        await reference.WriteAsync(bytes, CancellationToken.None);
        var expected = await reference.CommitAsync(CancellationToken.None);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => writer.CommitAsync(new CancellationToken(true)));
        Assert.False(await store[expected.Hash].ExistsAsync(CancellationToken.None));
    }
}
