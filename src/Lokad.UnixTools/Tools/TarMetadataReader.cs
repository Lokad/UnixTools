using System;
using System.Buffers.Binary;
using System.Formats.Tar;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Files;

namespace Lokad.UnixTools.Tools;

/// <summary>Bounds TAR metadata buffers and retained entry streams.</summary>
/// <remarks>Consume each entry's payload before requesting the next entry.</remarks>
public sealed class TarMetadataReader : IDisposable
{
    private const int RecordBytes = 512;
    private const int RetainedEntryBytes = 512;

    private readonly HeaderStream _stream;
    private readonly TarReader _reader;
    private readonly MemoryCapacity _memory;

    public TarMetadataReader(Stream source, IMemoryBudget memoryBudget)
        : this(source, memoryBudget, ignoreZeros: false) { }

    internal TarMetadataReader(Stream source, IMemoryBudget memoryBudget, bool ignoreZeros)
    {
        _memory = new MemoryCapacity(memoryBudget, RecordBytes);
        try
        {
            _stream = new HeaderStream(source, _memory, ignoreZeros);
            _reader = new TarReader(_stream, leaveOpen: true);
        }
        catch { _memory.Dispose(); throw; }
    }

    public async ValueTask<TarEntry?> GetNextEntryAsync(CancellationToken cancellationToken)
    {
        // TarReader retains entry streams, including entries skipped by the tool.
        _memory.Grow(RetainedEntryBytes);
        var entry = await _reader.GetNextEntryAsync(copyData: false, cancellationToken).ConfigureAwait(false);
        if (entry is not null)
        {
            _stream.BeginEntryData(entry.Length);
        }
        return entry;
    }

    // A rewrite streams a non-seekable snapshot once. Preserve all original
    // extension records as well as the raw header, including unknown PAX keys.
    internal async ValueTask<TarEntry?> CaptureNextAsync(ByteMemoryBuilder headers, CancellationToken token)
    {
        if (_stream.CanSeek)
            throw new InvalidOperationException("Header capture requires sequential input.");
        headers.Truncate(0);
        _stream.Capture = headers;
        try { return await GetNextEntryAsync(token).ConfigureAwait(false); }
        finally { _stream.Capture = null; }
    }

    public void Dispose()
    {
        try { _reader.Dispose(); }
        finally { _stream.Dispose(); _memory.Dispose(); }
    }

    // The caller owns the source stream. Only extension sizes are decoded here;
    // TarReader remains responsible for format validation and PAX size overrides.
    private sealed class HeaderStream(Stream source, MemoryCapacity memory, bool ignoreZeros) : Stream
    {
        private const int SizeOffset = 124;
        private const int SizeBytes = 12;
        private const int TypeOffset = 156;

        private readonly byte[] _header = new byte[RecordBytes];
        private int _headerOffset = RecordBytes;
        private ulong _dataRemaining;
        private bool _awaitingEntryData;
        private bool _extension;
        internal ByteMemoryBuilder? Capture { get; set; }
        private long _dataStart;
        private long _dataEnd;

        public void BeginEntryData(long length)
        {
            // Global PAX records are returned after their payload and padding have
            // already been consumed. Ordinary entries have not read any data yet.
            if (!_awaitingEntryData)
                return;

            if (length < 0)
                throw new InvalidDataException("invalid TAR entry size");
            // Use the final length, including any PAX override, to locate the next
            // header. Unsigned arithmetic also accommodates padding past long.MaxValue.
            SetDataLength(length);
            _awaitingEntryData = false;
        }

        private void SetDataLength(long length)
        {
            var padded = PaddedLength(length);
            if (source.CanSeek)
            {
                if (padded > (ulong)(source.Length - _dataStart))
                    throw new EndOfStreamException("TAR entry extends beyond the archive");
                _dataEnd = _dataStart + (long)padded;
                _dataRemaining = (ulong)(_dataEnd - source.Position);
            }
            else
                _dataRemaining = padded;
        }

        public override bool CanRead => true;
        public override bool CanSeek => source.CanSeek;
        public override bool CanWrite => false;
        public override long Length => source.Length;
        public override long Position
        {
            get => source.Position - (RecordBytes - _headerOffset);
            set => Seek(value, SeekOrigin.Begin);
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (buffer.IsEmpty)
                return 0;

            if (_headerOffset == RecordBytes)
            {
                if (_dataRemaining != 0)
                {
                    var read = await source.ReadAsync(
                        buffer[..(int)Math.Min((ulong)buffer.Length, _dataRemaining)], cancellationToken).ConfigureAwait(false);
                    if (_extension)
                        Capture?.Append(buffer.Span[..read]);
                    _dataRemaining -= (uint)read;
                    return read;
                }

                if (_awaitingEntryData)
                    throw new InvalidDataException("unexpected TAR data read before entry size was resolved");

                // Never expose even part of an unchecked header to TarReader.
                await source.ReadExactlyAsync(_header, cancellationToken).ConfigureAwait(false);
                // Only header boundaries are eligible. An all-zero payload or PAX
                // padding still belongs to the entry whose length was admitted.
                while (ignoreZeros && !_header.AsSpan().ContainsAnyExcept((byte)0))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var next = await source.ReadAtLeastAsync(_header, RecordBytes, throwOnEndOfStream: false,
                        cancellationToken).ConfigureAwait(false);
                    if (next == 0)
                        break; // Let TarReader consume the final end marker.
                    if (next != RecordBytes)
                        throw new EndOfStreamException("truncated TAR record after zero block");
                }
                if (Capture != null)
                {
                    if (_header.AsSpan().ContainsAnyExcept((byte)0))
                        ValidateChecksum(_header);
                    Capture.Append(_header.AsSpan());
                }
                CheckHeader();
                _headerOffset = 0;
            }

            var count = Math.Min(buffer.Length, RecordBytes - _headerOffset);
            _header.AsMemory(_headerOffset, count).CopyTo(buffer);
            _headerOffset += count;
            return count;

            void CheckHeader()
            {
                const int MetadataAllocationFactor = 8;
                var type = (TarEntryType)_header[TypeOffset];
                _dataStart = source.CanSeek ? source.Position : 0;
                _extension = type is TarEntryType.ExtendedAttributes or TarEntryType.GlobalExtendedAttributes
                    or TarEntryType.LongLink or TarEntryType.LongPath;
                if (!_extension)
                {
                    _awaitingEntryData = true;
                    return;
                }

                var size = ReadMetadataSize(_header.AsSpan(SizeOffset, SizeBytes));
                // Include raw metadata, decoded strings, dictionary entries and resize overlap.
                if (size > long.MaxValue / MetadataAllocationFactor)
                    throw new MemoryBudgetExceededException();
                memory.Grow(MetadataAllocationFactor * size);
                SetDataLength(size);

                static long ReadMetadataSize(ReadOnlySpan<byte> field)
                {
                    // Match TarReader's positive base-256 and null-terminated octal
                    // encodings. Negative or overflowing metadata lengths are invalid.
                    if (field[0] == 0x80)
                    {
                        var size = BinaryPrimitives.ReadInt64BigEndian(field[^sizeof(long)..]);
                        if (!field[1..^sizeof(long)].ContainsAnyExcept((byte)0) && size >= 0)
                            return size;
                        throw new InvalidDataException("invalid TAR metadata size");
                    }

                    var terminator = field.IndexOf((byte)0);
                    if (terminator >= 0)
                        field = field[..terminator];
                    field = field.Trim((byte)' ');
                    long value = 0;
                    foreach (var character in field)
                    {
                        if (character is < (byte)'0' or > (byte)'7')
                            throw new InvalidDataException("invalid TAR metadata size");
                        value = value * 8 + character - (byte)'0';
                    }
                    return value;
                }
            }
        }

        private static void ValidateChecksum(ReadOnlySpan<byte> header)
        {
            // The eight checksum bytes count as spaces. Reject bad headers
            // before a rewrite can turn damaged input into a shorter archive.
            var field = header.Slice(148, 8).TrimEnd((byte)' ').TrimEnd((byte)0).Trim((byte)' ');
            var expected = 0;
            foreach (var digit in field)
            {
                if (digit is < (byte)'0' or > (byte)'7')
                    throw new InvalidDataException("Invalid TAR checksum field");
                expected = expected * 8 + digit - '0';
            }
            var sum = 0;
            for (var index = 0; index < header.Length; index++)
                sum += index is >= 148 and < 156 ? ' ' : header[index];
            if (expected != sum)
                throw new InvalidDataException("Invalid TAR header checksum");
        }

        private static ulong PaddedLength(long length) =>
            ((ulong)length + RecordBytes - 1) / RecordBytes * RecordBytes;

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin)
        {
            if (!CanSeek)
                throw new NotSupportedException();
            var position = StreamSeeking.ResolvePosition(Position, Length, offset, origin);
            // TarReader skips using the final PAX-adjusted size before returning the entry.
            // Later seeks must stay within that entry; headers always pass through ReadAsync.
            if (_headerOffset != RecordBytes || position < _dataStart
                || (!_awaitingEntryData && position > _dataEnd))
                throw new InvalidDataException("seek outside the current TAR entry");
            if (position > Length)
                throw new EndOfStreamException("TAR entry extends beyond the archive");
            source.Position = position;
            if (!_awaitingEntryData)
                _dataRemaining = (ulong)(_dataEnd - position);
            return position;
        }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
