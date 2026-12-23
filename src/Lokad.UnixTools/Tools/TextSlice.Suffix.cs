using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

internal sealed partial class TextSlice
{
    // Account for array and linked-list node overhead as well as full block capacity.
    private const int BlockOverheadBytes = 128;

    private readonly record struct InputProcessingResult(ByteReadResult Read, bool MemoryLimitExceeded);

    private async ValueTask<InputProcessingResult> ProcessSuffixAsync(IShellHost host, FileDescriptor descriptor,
        bool allowSeeking, ShellOutputBuffer output, CancellationToken cancellationToken)
    {
        var omit = _selection == Selection.ExceptLast;
        using var source = new HostDescriptorReadStream(host, descriptor, cancellationToken);
        if (allowSeeking && !omit && _unit == Unit.Bytes)
            await source.EnableRandomAccessAsync(host.MemoryBudget, cancellationToken).ConfigureAwait(false);
        if (source.CanSeek)
            source.Position = _selection == Selection.Suffix
                ? Math.Max(0, source.Length - _count) : Math.Min(source.Length, Math.Max(0, _count - 1));

        // Whole-record readers would still materialize arbitrarily long lines in byte
        // mode and while skipping lines. Pack short reads into fixed-size blocks instead.
        using var memory = host.MemoryBudget.Reserve(BufferSize);
        var buffer = new byte[BufferSize];
        // A named file can supply a small suffix in a single positional read.
        // Leave the sequential cursor untouched if the block starts inside a needed record.
        if (allowSeeking && _selection == Selection.Suffix && _unit == Unit.Lines && _count < BufferSize &&
            await TryReadLastBlockAsync().ConfigureAwait(false) is { } suffix)
            return new InputProcessingResult(suffix, MemoryLimitExceeded: false);

        var blocks = new LinkedList<byte[]>();
        // Keep at most one removed node and reuse it before allocating another.
        // Active blocks and the cached spare share the session allowance.
        LinkedListNode<byte[]>? spareBlock = null;
        var headOffset = 0;
        var tailLength = 0;
        var retainedLength = 0L;
        var terminators = 0L;
        var skip = Math.Max(0, _count - 1);
        var read = ByteReadResult.EndOfFile;
        try
        {
            while (output.IsOpen)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ByteReadResult result;
                if (source.CanSeek)
                {
                    var count = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                    result = source.ReadFailure.Error is { } error
                        ? ByteReadResult.Failure(count, error, reachedEoF: true)
                        : count == 0 ? ByteReadResult.EndOfFile
                        : ByteReadResult.Success(count, source.Position >= source.Length);
                }
                else
                    result = await host.ReadBytesAsync(descriptor, buffer.AsMemory(0, BufferSize), cancellationToken)
                        .ConfigureAwait(false);
                ReadOnlyMemory<byte> content = buffer.AsMemory(0, result.BytesRead);
                if (source.CanSeek || (omit && _count == 0))
                    await output.WriteAsync(content).ConfigureAwait(false);
                else if (_selection == Selection.FromStart)
                {
                    content = content[PrefixLength(content, ref skip)..];
                    await output.WriteAsync(content).ConfigureAwait(false);
                }
                else if (!content.IsEmpty && !await RetainAsync(content).ConfigureAwait(false))
                {
                    return new InputProcessingResult(result, MemoryLimitExceeded: true);
                }

                if (result.IsError || result.ReachedEoF)
                {
                    read = result;
                    break;
                }
            }

            while (!omit && blocks.Count > 0 && output.IsOpen)
            {
                var content = HeadContent();
                await output.WriteAsync(content).ConfigureAwait(false);
                DiscardBytes(content.Length);
            }
            return new InputProcessingResult(read, MemoryLimitExceeded: false);
        }
        finally
        {
            blocks.Clear();
            spareBlock = null;
        }

        async ValueTask<ByteReadResult?> TryReadLastBlockAsync()
        {
            var info = await host.GetReadInfoAsync(descriptor, cancellationToken).ConfigureAwait(false);
            if (info.Error is { } error)
                return ByteReadResult.Failure(0, error, reachedEoF: true);
            if (!info.SupportsReadAt || info.Length is not { } length || length <= buffer.Length)
                return null;

            var result = await host.ReadAtAsync(descriptor, length - buffer.Length, buffer, cancellationToken)
                .ConfigureAwait(false);
            if (result.Read is not { } block || (!block.IsError && block.BytesRead != buffer.Length))
                return null;

            // Ignore a terminal delimiter. The preceding Nth delimiter proves the
            // suffix is complete, including an unterminated final record.
            var end = block.BytesRead;
            if (end > 0 && buffer[end - 1] == _delimiter)
                end--;
            for (var remaining = _count; remaining > 0; remaining--)
            {
                end = buffer.AsSpan(0, end).LastIndexOf(_delimiter);
                if (end < 0)
                {
                    if (!block.IsError)
                        return null;
                    break; // Preserve all available bytes on a partial failure.
                }
            }

            await output.WriteAsync(buffer.AsMemory(end + 1, block.BytesRead - end - 1)).ConfigureAwait(false);
            return block;
        }

        async ValueTask<bool> RetainAsync(ReadOnlyMemory<byte> content)
        {
            // Evict the same prefix for both commands. Negative head emits it as
            // soon as it is known, while tail emits the retained suffix at EOF.
            var excess = 0L;
            if (_unit == Unit.Lines)
            {
                terminators += content.Span.Count(_delimiter);
                excess = Math.Max(0, terminators - _count + (content.Span[^1] == _delimiter ? 0 : 1));
                terminators -= excess;
            }
            else
                excess = Math.Max(0, retainedLength + content.Length - _count);

            while (excess > 0 && blocks.Count > 0)
            {
                var head = HeadContent();
                var length = PrefixLength(head, ref excess);
                if (omit)
                {
                    await output.WriteAsync(head[..length]).ConfigureAwait(false);
                    if (!output.IsOpen)
                        return true;
                }
                DiscardBytes(length);
            }
            if (excess > 0)
            {
                var length = PrefixLength(content, ref excess);
                if (omit)
                {
                    await output.WriteAsync(content[..length]).ConfigureAwait(false);
                    if (!output.IsOpen)
                        return true;
                }
                content = content[length..];
            }

            while (!content.IsEmpty)
            {
                if (blocks.Last is not { } last || tailLength == BufferSize)
                {
                    if (spareBlock == null && !memory.TryResize(memory.Bytes + BufferSize + BlockOverheadBytes))
                        return false;
                    last = spareBlock ?? new LinkedListNode<byte[]>(new byte[BufferSize]);
                    spareBlock = null;
                    blocks.AddLast(last);
                    tailLength = 0;
                }
                var copied = Math.Min(BufferSize - tailLength, content.Length);
                content[..copied].CopyTo(last.Value.AsMemory(tailLength));
                tailLength += copied;
                retainedLength += copied;
                content = content[copied..];
            }
            return true;
        }

        ReadOnlyMemory<byte> HeadContent() => blocks.First is { } first
            ? first.Value.AsMemory(headOffset, (first == blocks.Last ? tailLength : BufferSize) - headOffset)
            : ReadOnlyMemory<byte>.Empty;

        void DiscardBytes(int count)
        {
            retainedLength -= count;
            while (count > 0)
            {
                var length = HeadContent().Length;
                if (count < length)
                {
                    headOffset += count;
                    return;
                }
                if (spareBlock != null)
                    memory.Resize(memory.Bytes - BufferSize - BlockOverheadBytes);
                spareBlock = blocks.First;
                blocks.RemoveFirst();
                headOffset = 0;
                count -= length;
            }
        }

        int PrefixLength(ReadOnlyMemory<byte> content, ref long remaining)
        {
            if (_unit == Unit.Bytes)
            {
                var length = (int)Math.Min(remaining, content.Length);
                remaining -= length;
                return length;
            }
            var offset = 0;
            while (remaining > 0)
            {
                var end = content.Span[offset..].IndexOf(_delimiter);
                if (end < 0)
                    return content.Length;
                offset += end + 1;
                remaining--;
            }
            return offset;
        }
    }
}
