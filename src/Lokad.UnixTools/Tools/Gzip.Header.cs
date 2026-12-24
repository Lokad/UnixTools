using System.Buffers.Binary;
using System.Text;
using Lokad.UnixTools.Helpers;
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

    private readonly record struct OriginalHeader(string? Name, DateTimeOffset? ModifiedAt)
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
        private int _nameLength;
        private byte[]? _nameBytes;

        // Observe counts header bytes as the reader fills, including optional
        // fields. Feed just those bytes to the decoder and leave read-ahead alone.
        internal async Task<bool> ReadHeaderAsync(LokadGzipMemberReader reader, CancellationToken token)
        {
            long consumed = 0;
            do
            {
                if ((await reader.PeekAsync(1, token).ConfigureAwait(false)).IsEmpty)
                    throw new InvalidDataException("Truncated gzip header");
                if (!reader.TryConsumeHeader((int)(_header - consumed)))
                    return false;
                consumed = _header;
            } while (_part != Part.Body);
            return true;
        }

        internal OriginalHeader Original(uint stamp)
        {
            string? name = null;
            if (_nameBytes != null)
            {
                var raw = _nameBytes.AsMemory(0, _nameLength);
                if (!System.Text.Unicode.Utf8.IsValid(raw.Span))
                    throw new InvalidDataException("Invalid gzip name");
                name = Utf8Text.Decode(raw);
                if (!ShellPath.IsValidChildName(name) || name.Contains('\\') || name.Length > PathResolution.MaximumPathCharacters)
                    throw new InvalidDataException("Invalid gzip name");
            }
            return new OriginalHeader(name, stamp == 0 ? null : DateTimeOffset.FromUnixTimeSeconds(stamp));
        }
    }
}
