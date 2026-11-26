using Lokad.UnixTools.Hosting.Memory;
using System.Buffers;
using Lokad.UnixTools.Helpers;
using Xunit;

namespace Lokad.UnixTools.Tests;

public sealed class BoundedMemoryStreamTests
{
    [Fact]
    public void BufferWriterAdmitsBeforeExposingMemoryAndPreservesCommittedBytesOnRefusal()
    {
        var governor = new MemoryGovernor(512);
        using (var stream = BoundedMemoryStream.CreateGoverned(1024,
            () => new InvalidDataException("output limit"), governor))
        {
            IBufferWriter<byte> writer = stream;
            var writable = writer.GetMemory(128);
            Assert.True(governor.ReservedBytes >= writable.Length);
            writable.Span[..128].Fill(42);
            writer.Advance(128);

            Assert.Throws<MemoryBudgetExceededException>(() => writer.GetMemory(129));
            Assert.Equal(128, stream.Length);
            Assert.All(stream.ToArray(), value => Assert.Equal(42, value));
            Assert.Equal(stream.Capacity, governor.ReservedBytes);
        }
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Fact]
    public void RepeatedWritesAdmitOnlyBufferGrowthAndRefundOnDispose()
    {
        const int Writes = 10_000;
        var governor = new MemoryGovernor(64 * 1024);
        var counted = new Lokad.UnixTools.Tests.CountingMemoryBudget(governor);
        using (var stream = BoundedMemoryStream.CreateGoverned(Writes,
            () => new InvalidDataException("output limit"), counted))
        {
            for (var i = 0; i < Writes; i++)
                stream.WriteByte(1);
            Assert.Equal(Writes, stream.Length);
            Assert.Equal(stream.Capacity, governor.ReservedBytes);
            Assert.InRange(counted.AdmissionCalls, 1, 32);
        }
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Fact]
    public void RefusedReplacementPreservesBufferAndItsCharge()
    {
        var governor = new MemoryGovernor(512);
        using (var stream = BoundedMemoryStream.CreateGoverned(1024,
            () => new InvalidDataException("output limit"), governor))
        {
            var content = new byte[128];
            stream.Write(content);
            Assert.Throws<MemoryBudgetExceededException>(() => stream.Write(new byte[129]));
            Assert.Equal(content, stream.ToArray());
            Assert.Equal(stream.Capacity, governor.ReservedBytes);
        }
        Assert.Equal(0, governor.ReservedBytes);
    }
}
