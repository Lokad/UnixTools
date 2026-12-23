using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools;

/// <summary>Optional counters for one diagnostic run. Read only once execution has stopped.</summary>
internal sealed class HostCounters
{
    public long Reads, OfferedBytes, Writes, AcceptedBytes, PipeReads, PipeReadBytes, PipeWrites, PipeWriteBytes;
    public long Opens, MetadataCalls, Paths, ListingCalls, Directories, Copies, Renames;

    internal void OnRead(int count, bool pipe)
    {
        Interlocked.Increment(ref Reads);
        Interlocked.Add(ref OfferedBytes, count);
        if (!pipe) return;
        Interlocked.Increment(ref PipeReads);
        Interlocked.Add(ref PipeReadBytes, count);
    }

    internal async ValueTask<DescriptorReadBuffer> ObserveAsync(ValueTask<DescriptorReadBuffer> read, bool pipe)
    {
        var buffer = await read.ConfigureAwait(false);
        OnRead(buffer.Result.BytesRead, pipe);
        return buffer;
    }

    internal void OnWrite(int count, bool pipe)
    {
        Interlocked.Increment(ref Writes);
        Interlocked.Add(ref AcceptedBytes, count);
        if (!pipe) return;
        Interlocked.Increment(ref PipeWrites);
        Interlocked.Add(ref PipeWriteBytes, count);
    }

    internal void Open() => Interlocked.Increment(ref Opens);
    internal void Copy() => Interlocked.Increment(ref Copies);
    internal void Rename() => Interlocked.Increment(ref Renames);

    internal void Resolve(int count)
    {
        Interlocked.Increment(ref MetadataCalls);
        Interlocked.Add(ref Paths, count);
    }

    internal void List(int count)
    {
        Interlocked.Increment(ref ListingCalls);
        Interlocked.Add(ref Directories, count);
    }
}
