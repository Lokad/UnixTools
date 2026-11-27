using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tests;

public sealed class DescriptorReadAdapterTests
{
    [Fact]
    public void ForeignBorrowReusesStorageAndTracksCursorChanges()
    {
        var source = new byte[] { 1, 2, 3 };
        long cursor = 12;
        var owner = new DescriptorReadBufferOwner(count => cursor += count, new MemoryGovernor(0),
            () => cursor, count => source.AsMemory(0, count));

        using var first = owner.Borrow(source, ByteReadResult.Success(3, false), canRetain: false);
        var continuation = new DescriptorReadRequest(3, 4, first.Position);
        Assert.Equal((owner, 12L), continuation.Continuation);
        Assert.Equal(3, continuation.MinimumBytes);
        Assert.True(first.Retain(2).Equals(source.AsMemory(0, 2)));

        first.Consume(2);
        first.Dispose();
        Assert.Equal(14, owner.Position);
        Assert.Equal(1, continuation.MinimumBytes);
    }
}
