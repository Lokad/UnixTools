using System.Runtime.CompilerServices;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

internal sealed partial class SedFiles
{
    private sealed record Source(ResolvedPath Path, FileDescriptor Descriptor, DelimitedRecordReader Reader, MemoryCapacity Memory);
    private readonly Dictionary<FilePathLookup, Source?> _readers = [];
    private readonly List<(ResolvedPath Path, int Offset)> _pending = [];
    private readonly MemoryCapacity _queueMemory = new(host.MemoryBudget, 0);

    internal bool HasPending => _pending.Count != 0;

    // Record positions in the append buffer so r commands interleave with a and R.
    internal void Queue(ResolvedPath path, int offset)
    {
        if (_pending.Count == _pending.Capacity)
            _queueMemory.Resize(192L * Math.Max(4, _pending.Count * 2));
        _pending.Add((path, offset));
    }

    internal async IAsyncEnumerable<ReadOnlyMemory<byte>> DrainAsync(ReadOnlyMemory<byte> data,
        [EnumeratorCancellation] CancellationToken token)
    {
        var offset = 0;
        foreach (var item in _pending)
        {
            // Even an unreadable r file finishes a preceding unterminated pattern.
            yield return data[offset..item.Offset];
            offset = item.Offset;
            await foreach (var bytes in ReadFileAsync(item.Path, token).ConfigureAwait(false))
                yield return bytes;
            if (Failed)
                yield break;
        }
        if (offset < data.Length)
            yield return data[offset..];
        _pending.Clear();
    }

    internal async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadFileAsync(ResolvedPath path,
        [EnumeratorCancellation] CancellationToken token)
    {
        // GNU r treats a file that cannot be opened as empty. Stream the contents at
        // queue drain time, so neither the file nor its longest line must fit in memory.
        var open = await host.OpenFileAsync(path.Lookup, token).ConfigureAwait(false);
        if (open.FileDescriptor is not { } descriptor)
            yield break;
        var completed = false;
        try
        {
            const int size = 32 * 1024;
            using var memory = host.MemoryBudget.Reserve(size);
            var buffer = new byte[size];
            while (true)
            {
                token.ThrowIfCancellationRequested();
                var read = await host.ReadBytesAsync(descriptor, buffer, token).ConfigureAwait(false);
                if (read.BytesRead > 0)
                    yield return buffer.AsMemory(0, read.BytesRead);
                if (read.Error is { } error)
                {
                    await FailAsync(path, error, token).ConfigureAwait(false);
                    yield break;
                }
                if (read.ReachedEoF)
                    break;
            }
            completed = true;
        }
        finally
        {
            var close = await ShellDescriptorCleanup.TryCloseOwnedAsync(host, descriptor).ConfigureAwait(false);
            if (completed)
            {
                close.Exception?.Throw();
                if (close.Error is { } error)
                    await FailAsync(path, error, token).ConfigureAwait(false);
            }
        }
    }

    internal async Task AppendRecordAsync(ResolvedPath path, ByteMemoryBuilder output, CancellationToken token)
    {
        if (!_readers.TryGetValue(path.Lookup, out var source))
        {
            _readers.Add(path.Lookup, null);
            var open = await host.OpenFileAsync(path.Lookup, token).ConfigureAwait(false);
            if (open.FileDescriptor is not { } descriptor)
                return;
            var memory = new MemoryCapacity(host.MemoryBudget, 0);
            try
            {
                var reader = new DelimitedRecordReader(host, descriptor, invocation.Terminator, DelimitedRecordStorage.Reusable,
                    memory.Grow, keepBorrow: false, token);
                _readers[path.Lookup] = source = new Source(path, descriptor, reader, memory);
            }
            catch
            {
                memory.Dispose();
                await ShellDescriptorCleanup.TryCloseOwnedAsync(host, descriptor).ConfigureAwait(false);
                throw;
            }
        }
        if (source == null)
            return;
        var record = await source.Reader.ReadNextAsync().ConfigureAwait(false);
        if (record is { } line)
        {
            output.Append(line.Content);
            if (line.HasTerminator)
                output.Append(invocation.Terminator);
            source.Memory.Resize(DelimitedRecordReader.RawReadBufferMemoryBytes);
        }
        if (source.Reader.ReadFailure.Error is { } error)
            await FailAsync(path, error, token).ConfigureAwait(false);
    }

    internal async Task<bool> RewindAsync(CancellationToken token)
    {
        _pending.Clear();
        if (await CloseReadersAsync().ConfigureAwait(false) is not { } failure)
            return true;
        failure.Result.Exception?.Throw();
        await FailAsync(failure.Path, failure.Result.Error, token).ConfigureAwait(false);
        return false;
    }

    private async Task<(ResolvedPath Path, DescriptorCloseResult Result)?> CloseReadersAsync()
    {
        (ResolvedPath Path, DescriptorCloseResult Result)? failure = null;
        foreach (var source in _readers.Values)
        {
            if (source == null)
                continue;
            source.Reader.Dispose();
            source.Memory.Dispose();
            var result = await ShellDescriptorCleanup.TryCloseOwnedAsync(host, source.Descriptor).ConfigureAwait(false);
            if (!result.Closed)
                failure ??= (source.Path, result);
        }
        _readers.Clear();
        return failure;
    }

    private async Task FailAsync(ResolvedPath path, OperationError? error, CancellationToken token)
    {
        Failed = true;
        await diagnostics.WriteAsync(ShellToolErrors.FormatPathError("sed", path.Display, error), token)
            .ConfigureAwait(false);
    }
}
