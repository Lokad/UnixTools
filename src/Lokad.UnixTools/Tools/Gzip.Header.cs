using System.Buffers.Binary;
using System.Text;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

public sealed partial class Gzip
{
    private static readonly ReadOnlyMemory<byte> HelpMessage = Utf8Text.Encode("""
        Usage: gzip [OPTION]... [FILE]...
               gunzip [OPTION]... [FILE]...
          -c, --stdout       write to standard output
          -d, --decompress   decompress (default for gunzip)
          -f, --force        replace regular suffix-derived outputs or pass plain input to stdout
          -k, --keep         retain input files
          -l, --list         list compressed and uncompressed sizes
          -n, --no-name      omit and ignore original names and times (default)
          -N, --name         save basename and time, restore a safe sibling name
          -q, --quiet        suppress warnings and listing headings
          -r, --recursive    process directories recursively
          -S, --suffix SUF   use SUF instead of .gz
          -t, --test         check integrity
          -v, --verbose      report progress or detailed listings
          -1 .. -9           fast or optimal compression
              --help         display this help and exit

        The last of -n and -N applies. A different name from a gzip header
        must be unoccupied even with -f. Filesystem times are not restored.
        """);

    private static string ReplaceBasename(ReadOnlyMemory<byte> display, string name)
    {
        var path = Utf8Text.Decode(display);
        return string.Concat(path.AsSpan(0, path.LastIndexOf('/') + 1), name);
    }

    private readonly record struct OriginalHeader(ReadOnlyMemory<byte> Prefix, string? Name, DateTimeOffset? ModifiedAt)
    {
        internal static byte[] Encode(string name, uint seconds)
        {
            var header = new byte[11 + Encoding.UTF8.GetByteCount(name)];
            header[0] = 0x1f;
            header[1] = 0x8b;
            header[2] = 8; // DEFLATE
            header[3] = 8; // FNAME
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), seconds);
            Encoding.UTF8.GetBytes(name, header.AsSpan(10));
            return header;
        }
    }

    private sealed partial class GzipFraming
    {
        private int _nameStart;
        private int _nameEnd = -1;

        // The host may be forward-only. Replay the inspected bytes once to the
        // normal decoder, which still checks every member, header CRC and trailer.
        internal async Task<OriginalHeader> ReadOriginalHeaderAsync(Stream input, CancellationToken token)
        {
            // Fixed header, maximum 16-bit extra field and a bounded UTF-8 name.
            var bytes = new byte[12 + ushort.MaxValue + PathResolution.MaximumPathCharacters * 4 + 1];
            var used = 0;
            while (_nameEnd < 0)
            {
                if (used == bytes.Length)
                    throw new InvalidDataException("Gzip name too long");
                var read = await input.ReadAsync(bytes.AsMemory(used), token).ConfigureAwait(false);
                if (read == 0)
                    throw new InvalidDataException("Truncated gzip header");
                used += read;
            }
            if (bytes[0] != 0x1f || bytes[1] != 0x8b || bytes[2] != 8 || (bytes[3] & 0xe0) != 0)
                throw new InvalidDataException("Invalid gzip header");

            string? name = null;
            if (_nameEnd > 0)
            {
                var raw = bytes.AsMemory(_nameStart, _nameEnd - _nameStart);
                if (raw.Length > PathResolution.MaximumPathCharacters * 4 || !System.Text.Unicode.Utf8.IsValid(raw.Span))
                    throw new InvalidDataException("Invalid gzip name");
                name = Utf8Text.Decode(raw);
                if (!ShellPath.IsValidChildName(name) || name.Contains('\\') || name.Length > PathResolution.MaximumPathCharacters)
                    throw new InvalidDataException("Invalid gzip name");
            }
            var stamp = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4));
            return new OriginalHeader(bytes.AsMemory(0, used), name,
                stamp == 0 ? null : DateTimeOffset.FromUnixTimeSeconds(stamp));
        }
    }
}
