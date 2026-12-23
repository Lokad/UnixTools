using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

public sealed partial class Split
{
    /// <summary>Each read borrows a slice until the next call. The caller owns the input descriptor.</summary>
    private sealed class ChunkReader(IShellHost host, FileDescriptor input, Memory<byte> buffer, byte separator, CancellationToken token) : IDisposable
    {
        private ReadOnlyMemory<byte> _remaining;
        private bool _finished;
        private ByteMemoryBuilder? _replay;
        private ChunkLimit _limit;
        private long _unitsRemaining;

        // -C retains only an undecided record tail across host reads.
        private ByteMemoryBuilder? _tail;
        private bool _hasRecord;

        public long Delivered { get; private set; }

        public async ValueTask<long> MeasureAsync()
        {
            _replay = new ByteMemoryBuilder(0, host.MemoryBudget);
            while (await EnsureBufferedAsync().ConfigureAwait(false))
            {
                _replay.Append(_remaining);
                _remaining = default;
            }
            _remaining = _replay.ToMemory();
            return _remaining.Length;
        }

        public ByteReadResult ReadFailure { get; private set; }

        public async ValueTask<bool> StartChunkAsync(ChunkLimit limit)
        {
            _limit = limit;
            _unitsRemaining = limit.Count;
            _hasRecord = false;
            return limit.Count > 0 && (_tail is { Length: > 0 } || await EnsureBufferedAsync().ConfigureAwait(false));
        }

        public async Task CopyChunkAsync(Stream output)
        {
            while (await ReadPieceAsync().ConfigureAwait(false) is { IsEmpty: false } piece)
            {
                Delivered += piece.Length;
                await output.WriteAsync(piece, token).ConfigureAwait(false);
            }
        }

        public async ValueTask<ReadOnlyMemory<byte>> ReadPieceAsync()
        {
            token.ThrowIfCancellationRequested();
            if (_unitsRemaining == 0)
                return default;
            if (_limit.Kind == ChunkKind.LineBytes)
                return await ReadLineBytesAsync().ConfigureAwait(false);
            if (!await EnsureBufferedAsync().ConfigureAwait(false))
                return default;

            var available = _remaining[..Math.Min(_remaining.Length, buffer.Length)];
            int length;
            if (_limit.Kind == ChunkKind.Bytes)
            {
                length = (int)Math.Min(available.Length, _unitsRemaining);
                _unitsRemaining -= length;
            }
            else if (_limit.Kind == ChunkKind.ThroughRecord)
            {
                // Reach the target byte, then continue to the first record boundary.
                // A remaining count of 1 tests the first byte on the next read.
                var start = (int)Math.Min(_unitsRemaining - 1, available.Length);
                var delimiter = available.Span[start..].IndexOf(separator);
                length = delimiter < 0 ? available.Length : start + delimiter + 1;
                _unitsRemaining = delimiter < 0 ? Math.Max(1, _unitsRemaining - length) : 0;
            }
            else
            {
                length = GetWriteLength(available.Span, _unitsRemaining, separator, out var newlineCount);
                _unitsRemaining -= newlineCount;
            }
            _remaining = _remaining[length..];
            return available[..length];

            static int GetWriteLength(ReadOnlySpan<byte> content, long linesRemaining, byte separator, out int newlineCount)
            {
                // Count a block at once when many records remain. Near a boundary,
                // avoid repeatedly counting the unread part for small chunks.
                if (linesRemaining >= content.Length / 16 &&
                    (newlineCount = content.Count(separator)) < linesRemaining)
                    return content.Length;

                newlineCount = 0;
                var offset = 0;
                while (offset < content.Length)
                {
                    var newline = content[offset..].IndexOf(separator);
                    if (newline < 0)
                        return content.Length;

                    newlineCount++;
                    offset += newline + 1;
                    if (newlineCount >= linesRemaining)
                        return offset;
                }

                return content.Length;
            }
        }

        private async ValueTask<ReadOnlyMemory<byte>> ReadLineBytesAsync()
        {
            while (true)
            {
                if (!_hasRecord && _tail is { Length: > 0 })
                {
                    // This record did not fit in the preceding output file.
                    return PublishTail();
                }
                if (!await EnsureBufferedAsync().ConfigureAwait(false))
                {
                    if (_tail is not { Length: > 0 })
                        return default;
                    return PublishTail();
                }

                var room = _unitsRemaining - (_tail?.Length ?? 0);
                var window = _remaining[..(int)Math.Min(room, _remaining.Length)];
                var last = window.Span.LastIndexOf(separator);
                // GNU split closes a full window at its last delimiter. A shorter
                // final window also includes any unterminated record.
                var final = _finished && _remaining.Length < room;
                if (last >= 0 || final)
                {
                    if (_tail is { Length: > 0 })
                    {
                        // The next delimiter or EOF fits. Release the earlier part first.
                        return PublishTail();
                    }
                    _hasRecord = true;
                    return Take(final ? window : window[..(last + 1)]);
                }
                else if (!_hasRecord)
                {
                    // A long first record can be streamed in byte-sized chunks.
                    return Take(window);
                }
                else if (window.Length == room)
                {
                    // Leave the entire partial record for the next chunk.
                    return default;
                }
                else
                {
                    _tail ??= new ByteMemoryBuilder(0, host.MemoryBudget);
                    _tail.Append(window);
                    _remaining = _remaining[window.Length..];
                }
            }

            ReadOnlyMemory<byte> Take(ReadOnlyMemory<byte> piece)
            {
                _remaining = _remaining[piece.Length..];
                _unitsRemaining -= piece.Length;
                return piece;
            }

            ReadOnlyMemory<byte> PublishTail()
            {
                if (_tail == null)
                    return default;
                var piece = _tail.ToMemory();
                // Truncate only resets length. The caller finishes the write before the next read.
                _tail.Truncate(0);
                _unitsRemaining -= piece.Length;
                return piece;
            }
        }

        public void Dispose()
        {
            _tail?.Dispose();
            _replay?.Dispose();
        }

        private async ValueTask<bool> EnsureBufferedAsync()
        {
            token.ThrowIfCancellationRequested();
            if (_remaining.IsEmpty)
            {
                if (_finished)
                    return false;

                var read = await host.ReadBytesAsync(input, buffer, token).ConfigureAwait(false);
                if (read.IsError)
                    ReadFailure = read;
                _finished = read.IsError || read.ReachedEoF;
                // Drain any returned bytes, even across chunk boundaries, before reporting the read failure.
                _remaining = buffer[..read.BytesRead];
            }
            return !_remaining.IsEmpty;
        }
    }
}
