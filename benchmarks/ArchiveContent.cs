using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Lokad.UnixTools.Benchmarks;

internal static class ArchiveContent
{
    internal static Digest Gzip(ReadOnlyMemory<byte> compressed)
    {
        using var buffer = Open(compressed);
        using var gzip = new GZipStream(buffer, CompressionMode.Decompress);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var block = new byte[65536];
        long length = 0;
        int count;
        while ((count = gzip.Read(block)) > 0)
        {
            hash.AppendData(block.AsSpan(0, count));
            length += count;
        }
        return new(length, Convert.ToHexString(hash.GetHashAndReset()));
    }

    private static MemoryStream Open(ReadOnlyMemory<byte> bytes) =>
        MemoryMarshal.TryGetArray(bytes, out var array) && array.Array is { } data
            ? new MemoryStream(data, array.Offset, array.Count, writable: false)
            : new MemoryStream(bytes.ToArray(), writable: false);

    internal static Digest Tar(ReadOnlyMemory<byte> bytes)
    {
        using var stream = Open(bytes);
        return Tar(stream);
    }

    // GNU and managed tar use different headers. Compare logical members in archive order.
    internal static Digest Tar(Stream stream)
    {
        using var reader = new TarReader(stream, leaveOpen: true);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long bytes = 0;
        while (reader.GetNextEntry() is { } entry)
        {
            var directory = entry.EntryType == TarEntryType.Directory;
            if (!directory && entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
                throw new InvalidDataException($"Unexpected member kind {entry.EntryType}");
            hash.AppendData(Encoding.UTF8.GetBytes((directory ? "D" : "F") + entry.Name + "\0"));
            if (directory) continue;
            bytes += entry.Length;
            hash.AppendData(entry.DataStream == null ? SHA256.HashData(ReadOnlySpan<byte>.Empty)
                : SHA256.HashData(entry.DataStream));
        }
        return new(bytes, Convert.ToHexString(hash.GetHashAndReset()));
    }
}
