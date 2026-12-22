using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Helpers;

/// <summary>Bounds ZIP directory metadata before an archive reader allocates entries.</summary>
public sealed class ZipArchiveInput : IDisposable
{
    private readonly IMemoryScope _memory;
    private readonly DirectoryData _directory;
    private bool _leaveOpen;

    private sealed record DirectoryData(
        IReadOnlyList<ZipEntryMetadata> Entries, IReadOnlyList<long> Offsets, long Start);

    private ZipArchiveInput(Stream stream, DirectoryData entries, IMemoryScope memory)
    {
        Stream = stream;
        _directory = entries;
        _memory = memory;
    }

    public Stream Stream { get; }
    public IReadOnlyList<ZipEntryMetadata> Entries => _directory.Entries;

    public void Dispose()
    {
        try { if (!_leaveOpen) Stream.Dispose(); }
        finally { _memory.Dispose(); }
    }

    // One EOCD search window, including the maximum ZIP comment.
    private const int ReadBufferBytes = ushort.MaxValue + 22;
    // Fixed codec and parser workspace is separate from retained entry metadata.
    private const int ArchiveWorkspaceBytes = 256 * 1024;

    /// <summary>Validates a seekable input without buffering its payloads. The caller owns the input stream.</summary>
    public static async Task<ZipArchiveInput> OpenAsync(Stream source, IMemoryBudget budget, CancellationToken cancel)
    {
        var memory = budget.CreateScope();
        try
        {
            if (!source.CanSeek)
                throw new InvalidDataException("invalid ZIP directory");
            using var workspace = memory.Reserve(ReadBufferBytes);
            var buffer = new byte[ReadBufferBytes];
            var entries = await ValidateDirectoryAsync(source, buffer, memory, cancel).ConfigureAwait(false);
            source.Position = 0;
            return new ZipArchiveInput(source, entries, memory) { _leaveOpen = true };
        }
        catch
        {
            memory.Dispose();
            throw;
        }
    }

    /// <summary>Admits directory metadata and preserves bounded seeking for owned file inputs.</summary>
    /// <remarks>
    /// Borrowed inputs remain sequential. Sources without seeking are buffered against the same
    /// allowance before parsing; admission refusal fails without retrying another storage strategy.
    /// The caller owns the returned input; the original descriptor remains borrowed.
    /// </remarks>
    public static async Task<ZipArchiveInput> ReadAsync(
        IShellHost host, FileDescriptor descriptor, bool allowSeeking, CancellationToken ct)
    {
        var memory = host.MemoryBudget.CreateScope();
        var source = new HostDescriptorReadStream(host, descriptor, ct);
        Stream input = source;
        try
        {
            var storage = memory.Reserve(ReadBufferBytes + ArchiveWorkspaceBytes);
            if (allowSeeking)
                await source.EnableRandomAccessAsync(memory, ct).ConfigureAwait(false);
            var buffer = new byte[ReadBufferBytes];
            if (!source.CanSeek)
            {
                var buffered = BoundedMemoryStream.CreateGoverned(ByteMemoryBuilder.MaxMemoryBuilderBytes,
                    static () => new MemoryBudgetExceededException(), memory);
                input = buffered;
                while (true)
                {
                    var count = await source.ReadAsync(buffer.AsMemory(0, DescriptorReader.BufferSize), ct).ConfigureAwait(false);
                    source.ReadFailure.ThrowIfError();
                    if (count == 0)
                        break;
                    buffered.Write(buffer, 0, count);
                }
                source.Dispose();
            }

            var entries = await ValidateDirectoryAsync(input, buffer, memory, ct).ConfigureAwait(false);
            source.ReadFailure.ThrowIfError();
            storage.Resize(storage.Bytes - ReadBufferBytes);
            input.Position = 0;
            return new ZipArchiveInput(input, entries, memory);
        }
        catch
        {
            try { input.Dispose(); }
            finally { source.Dispose(); memory.Dispose(); }
            throw;
        }
    }

    // The .NET 11 ZIP reader can throw on a CRC mismatch before returning its final
    // chunk. Read stored and deflated payloads through a bounded cursor so that
    // verification runs after delivery on every runtime. One active member at a time.
    internal async ValueTask<(Stream Content, long? ModifiedSeconds)> OpenPayloadAsync(
        int index, ZipArchiveEntry entry, Memory<byte> scratch, bool readTimestamp, CancellationToken ct)
    {
        var method = Entries[index].CompressionMethod;
        if (entry.IsEncrypted || method is not (0 or 8))
            return (await entry.OpenAsync(ct).ConfigureAwait(false), null);

        const int HeaderSize = 30;
        var offset = _directory.Offsets[index];
        if (offset > _directory.Start - HeaderSize)
            throw InvalidMember();

        Stream.Position = offset;
        await Stream.ReadExactlyAsync(scratch[..HeaderSize], ct).ConfigureAwait(false);
        if (!scratch.Span[..4].SequenceEqual("PK\x03\x04"u8)
            || (scratch.Span[6] & 1) != 0
            || BinaryPrimitives.ReadUInt16LittleEndian(scratch.Span[8..]) != method)
            throw InvalidMember();

        var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(scratch.Span[26..]);
        var extraLength = BinaryPrimitives.ReadUInt16LittleEndian(scratch.Span[28..]);
        var variableLength = nameLength + extraLength;
        var remaining = entry.CompressedLength;
        if (remaining < 0 || remaining > _directory.Start - Stream.Position - variableLength
            || (method == 0 && remaining != entry.Length))
            throw InvalidMember();

        long? modified = null;
        Stream.Position += nameLength;
        if (readTimestamp && extraLength > 0)
        {
            // Info-ZIP consults the local header for extraction. Both callers
            // supply a 64 KiB copy buffer, enough for the largest extra field.
            await Stream.ReadExactlyAsync(scratch[..extraLength], ct).ConfigureAwait(false);
            modified = ReadModificationTime(scratch.Span[..extraLength]);
        }
        else
            Stream.Position += extraLength;
        var payload = new HostDescriptorReadStream(ReadPayloadAsync, ct);
        return (method == 0 ? payload : new DeflateStream(payload, CompressionMode.Decompress), modified);

        static long? ReadModificationTime(ReadOnlySpan<byte> fields)
        {
            while (fields.Length >= 4)
            {
                var tag = BinaryPrimitives.ReadUInt16LittleEndian(fields);
                var size = BinaryPrimitives.ReadUInt16LittleEndian(fields[2..]);
                fields = fields[4..];
                if (size > fields.Length)
                    break;
                if (tag == 0x5455 && size >= 5 && (fields[0] & 1) != 0)
                    return BinaryPrimitives.ReadInt32LittleEndian(fields[1..]);
                fields = fields[size..];
            }
            return null;
        }

        InvalidDataException InvalidMember() => new($"invalid ZIP member {entry.FullName}");

        async ValueTask<ByteReadResult> ReadPayloadAsync(Memory<byte> buffer, CancellationToken token)
        {
            if (remaining == 0)
                return ByteReadResult.EndOfFile;
            var count = await Stream.ReadAsync(buffer[..(int)Math.Min(buffer.Length, remaining)], token)
                .ConfigureAwait(false);
            if (count == 0)
                throw InvalidMember();
            remaining -= count;
            return ByteReadResult.Success(count, remaining == 0);
        }
    }

    private static async Task<DirectoryData> ValidateDirectoryAsync(
        Stream input, byte[] buffer, IMemoryBudget memory, CancellationToken ct)
    {
        const int EndRecordBytes = 22;
        const int Zip64LocatorBytes = 20;
        const int Zip64EndRecordBytes = 56;
        const int DirectoryHeaderBytes = 46;
        // Entry objects plus auxiliary list capacity, including replacement overlap.
        const int EntryOverheadBytes = 512;
        const long DecodedHeaderBytesPerSourceByte = 4;

        var tailBytes = (int)Math.Min(input.Length, EndRecordBytes);
        await ReadAtAsync(input.Length - tailBytes, tailBytes).ConfigureAwait(false);
        if (tailBytes < EndRecordBytes)
            throw InvalidDirectory();
        // Match ZipArchive's last EOCD signature; an invalid final record must not
        // fall back to an earlier, more permissive signature inside the comment.
        var signature = buffer.AsSpan(0, 4).SequenceEqual("PK\x05\x06"u8) ? 0 : -1;
        if (signature < 0)
        {
            tailBytes = (int)Math.Min(input.Length, ReadBufferBytes);
            await ReadAtAsync(input.Length - tailBytes, tailBytes).ConfigureAwait(false);
            signature = buffer.AsSpan(0, tailBytes - EndRecordBytes + 4).LastIndexOf("PK\x05\x06"u8);
        }
        if (signature < 0)
            throw InvalidDirectory();
        var endOffset = input.Length - tailBytes + signature;
        var disk = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(signature + 4));
        ulong entries = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(signature + 10));
        ulong directoryOffset = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(signature + 16));
        var commentBytes = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(signature + 20));
        if (commentBytes > input.Length - endOffset - EndRecordBytes || disk is not (0 or ushort.MaxValue))
            throw InvalidDirectory();

        if (disk == ushort.MaxValue || entries == ushort.MaxValue || directoryOffset == uint.MaxValue)
        {
            await ReadAtAsync(endOffset - Zip64LocatorBytes, Zip64LocatorBytes).ConfigureAwait(false);
            if (!buffer.AsSpan(0, 4).SequenceEqual("PK\x06\x07"u8))
                throw InvalidDirectory();
            var recordOffset = BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(8));
            if (recordOffset > (ulong)Math.Max(0, input.Length - Zip64EndRecordBytes))
                throw InvalidDirectory();
            await ReadAtAsync((long)recordOffset, Zip64EndRecordBytes).ConfigureAwait(false);
            if (!buffer.AsSpan(0, 4).SequenceEqual("PK\x06\x06"u8))
                throw InvalidDirectory();
            entries = BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(32));
            directoryOffset = BinaryPrimitives.ReadUInt64LittleEndian(buffer.AsSpan(48));
        }
        if (directoryOffset > (ulong)endOffset)
            throw InvalidDirectory();

        var position = (long)directoryOffset;
        var metadata = new List<ZipEntryMetadata>();
        var offsets = new List<long>();
        // Prepay metadata in batches during the scan, so oversized directories fail early.
        using var metadataMemory = new MemoryCapacity(memory, 0);
        while (position <= input.Length - 4)
        {
            await ReadAtAsync(position, 4).ConfigureAwait(false);
            if (!buffer.AsSpan(0, 4).SequenceEqual("PK\x01\x02"u8))
                break;
            await ReadAtAsync(position, DirectoryHeaderBytes).ConfigureAwait(false);
            var extraBytes = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(30));
            var headerBytes = DirectoryHeaderBytes
                + BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(28))
                + extraBytes
                + BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(32));
            if (headerBytes > input.Length - position)
                throw InvalidDirectory();
            metadataMemory.Grow(EntryOverheadBytes + DecodedHeaderBytesPerSourceByte * headerBytes);
            metadata.Add(new ZipEntryMetadata(
                buffer[4], buffer[5], buffer[6],
                BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(8)),
                BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(10)),
                extraBytes, BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(36))));
            var offset = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(42));
            offsets.Add(offset == uint.MaxValue ? await ReadZip64OffsetAsync().ConfigureAwait(false) : offset);
            position += headerBytes;

            async ValueTask<long> ReadZip64OffsetAsync()
            {
                // In the ZIP64 extra field only sentinel-valued fields appear, in order.
                var skip = (BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(24)) == uint.MaxValue ? 8 : 0)
                    + (BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(20)) == uint.MaxValue ? 8 : 0);
                var nameBytes = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(28));
                await ReadAtAsync(position + DirectoryHeaderBytes + nameBytes, extraBytes).ConfigureAwait(false);
                for (var start = 0; start <= extraBytes - 4;)
                {
                    var tag = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(start));
                    var size = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(start + 2));
                    start += 4;
                    if (size > extraBytes - start)
                        throw InvalidDirectory();
                    if (tag == 1 && size >= skip + 8)
                    {
                        var value = BinaryPrimitives.ReadInt64LittleEndian(buffer.AsSpan(start + skip));
                        return value >= 0 ? value : throw InvalidDirectory();
                    }
                    start += size;
                }
                throw InvalidDirectory();
            }
        }
        if ((ulong)metadata.Count != entries)
            throw InvalidDirectory();

        metadataMemory.DetachReservation();
        return new DirectoryData(metadata, offsets, (long)directoryOffset);

        async ValueTask ReadAtAsync(long position, int count)
        {
            ct.ThrowIfCancellationRequested();
            if (position < 0 || position > input.Length - count)
                throw InvalidDirectory();
            input.Position = position;
            try { await input.ReadExactlyAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false); }
            catch (EndOfStreamException) { throw InvalidDirectory(); }
        }

        static InvalidDataException InvalidDirectory() => new("invalid ZIP directory");
    }
}

/// <summary>Central-directory fields not exposed by ZipArchiveEntry, collected during validation.</summary>
public readonly record struct ZipEntryMetadata(
    byte VersionMadeBy, byte HostSystem, byte VersionRequired, ushort Flags,
    ushort CompressionMethod, ushort ExtraFieldBytes, ushort InternalAttributes);
