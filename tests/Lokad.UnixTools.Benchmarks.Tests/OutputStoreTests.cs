using Lokad.ContentAddr;
using Lokad.ContentAddr.Memory;

namespace Lokad.UnixTools.Benchmarks.Tests;

public sealed class OutputStoreTests
{
    [Theory]
    [InlineData(65537, 0)]
    [InlineData(8192, 8192 * 3)]
    [InlineData(3, 4096 * 3 + 1)]
    [InlineData(1024 * 1024, 1024 * 1024 + 9)]
    public async Task PublishedFilesHaveIndependentSeekableReaders(int first, int rest)
    {
        var token = CancellationToken.None;
        var store = new OutputStore();
        var data = new byte[first + rest];
        new Random(211).NextBytes(data);
        using var reference = new MemoryStore().StartWriting();
        var expected = await reference.WriteAndCommitAsync(data, token);
        var blob = store[expected.Hash];
        using (var writer = store.StartWriting())
        {
            await writer.WriteAsync(ReadOnlyMemory<byte>.Empty, token);
            var borrowed = data.ToArray();
            await writer.WriteAsync(borrowed.AsMemory(0, first), token);
            for (var start = first; start < borrowed.Length; start += 10007)
                await writer.WriteAsync(borrowed.AsMemory(start, Math.Min(10007, borrowed.Length - start)), token);
            Array.Clear(borrowed);
            Assert.False(await blob.ExistsAsync(token));
            var committed = await writer.CommitAsync(token);
            Assert.Equal(expected.Hash, committed.Hash);
            Assert.Equal(expected.Size, committed.Size);
        }

        Assert.True(await blob.ExistsAsync(token));
        Assert.Equal(data.Length, await blob.GetSizeAsync(token));
        using var reader = await blob.OpenAsync(token);
        using var other = await blob.OpenAsync(token);
        Assert.True(reader.CanSeek);
        Assert.False(reader.CanWrite);
        Assert.Throws<NotSupportedException>(() => reader.WriteByte(0));
        Assert.Equal(data.Length, reader.Length);
        Assert.Equal(first - 1, reader.Seek(first - 1, SeekOrigin.Begin));
        var section = new byte[rest + 5];
        Assert.Equal(rest + 1, reader.Read(section));
        Assert.True(data.AsSpan(first - 1).SequenceEqual(section.AsSpan(0, rest + 1)));
        Assert.Equal(-1, reader.ReadByte());
        Assert.Equal(data.Length - 2, reader.Seek(-2, SeekOrigin.End));
        Assert.Equal(data[^2], reader.ReadByte());
        Assert.Equal(data.Length + 4, reader.Seek(5, SeekOrigin.Current));
        Assert.Equal(0, await reader.ReadAsync(section, token));
        Assert.Throws<IOException>(() => reader.Seek(-1, SeekOrigin.Begin));
        Assert.Equal(0, other.Position);
        using var copy = new MemoryStream();
        await other.CopyToAsync(copy, 32768, token);
        Assert.Equal(data, copy.ToArray());
    }

    [Fact]
    public async Task BlockReaderDoesNotAdvanceOnCancellationAndRejectsReadsAfterDisposal()
    {
        var store = new OutputStore();
        using var writer = store.StartWriting();
        await writer.WriteAsync("first"u8.ToArray(), CancellationToken.None);
        var written = await writer.WriteAndCommitAsync("second"u8.ToArray(), CancellationToken.None);
        using var reader = await store[written.Hash].OpenAsync(CancellationToken.None);
        reader.Position = 5;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await reader.ReadExactlyAsync(new byte[5], new CancellationToken(true)));
        Assert.Equal(5, reader.Position);
        Assert.Equal((byte)'s', reader.ReadByte());
        reader.Dispose();
        Assert.False(reader.CanRead);
        Assert.Throws<ObjectDisposedException>(() => reader.ReadByte());
    }

    [Fact]
    public async Task DuplicateCommitKeepsReadersAndTheFirstNonemptyReferences()
    {
        var token = CancellationToken.None;
        var store = new OutputStore();
        var data = "example"u8.ToArray();
        using var first = store.StartWriting();
        await first.WriteAsync(data.AsMemory(0, 1), token);
        var committed = await first.WriteAndCommitAsync(data.AsMemory(1), token);
        var blob = store[committed.Hash];
        using var reader = await blob.OpenAsync(token);
        Assert.Empty(await blob.GetReferencesAsync(token));
        Assert.Equal(data[0], reader.ReadByte());

        var one = new Hash(1, 2);
        var two = new Hash(3, 4);
        using (var second = store.StartWriting())
        {
            second.AddReferences([one, two, one]);
            Assert.Equal(blob.Hash, (await second.WriteAndCommitAsync(data, token)).Hash);
        }
        using (var third = store.StartWriting())
        {
            third.AddReference(two);
            await third.WriteAndCommitAsync(data, token);
        }
        Assert.Equal([one, two], await blob.GetReferencesAsync(token));
        using var remaining = new MemoryStream();
        await reader.CopyToAsync(remaining, token);
        Assert.Equal(data[1..], remaining.ToArray());
    }

    [Fact]
    public async Task CancelledBlockWriteCannotBePublished()
    {
        var store = new OutputStore();
        using var writer = store.StartWriting();
        await writer.WriteAsync("first"u8.ToArray(), CancellationToken.None);
        await writer.WriteAsync("second"u8.ToArray(), CancellationToken.None);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            writer.WriteAsync("third"u8.ToArray(), new CancellationToken(true)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => writer.CommitAsync(CancellationToken.None));
        Assert.False(store.HasFiles);
    }

    [Fact]
    public async Task EmptyCommitRemainsReadableAfterDisposal()
    {
        var store = new OutputStore();
        IReadBlobRef blob;
        using (var writer = store.StartWriting())
            blob = store[(await writer.CommitAsync(CancellationToken.None)).Hash];
        using var stream = await blob.OpenAsync(CancellationToken.None);
        Assert.False(stream.CanWrite);
        Assert.Equal(0, stream.Length);
        Assert.Equal(-1, stream.ReadByte());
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
