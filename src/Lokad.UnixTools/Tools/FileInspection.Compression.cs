using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

public sealed partial class FileInspection
{
    private enum Wrapper { Gzip, Zlib }

    private static Wrapper? CompressionOf(FileContentKind signature, ReadOnlySpan<byte> sample)
    {
        if (signature == FileContentKind.Gzip)
            return Wrapper.Gzip;
        // Common zlib headers with a 32 KiB window and no preset dictionary.
        if (sample is [0x78, 0x01 or 0x5e or 0x9c or 0xda, ..])
            return Wrapper.Zlib;
        return null;
    }

    private string InspectCompressed(byte[] sample, int length, bool complete, byte[] decoded, Wrapper wrapper,
        Presentation format, CancellationToken token)
    {
        // Only the captured bytes are available here. Never drain the input or
        // inflate a second layer. Inspection, unlike gunzip, can use a prefix.
        var inner = DescribeContents();
        if (format.Inspection == Inspection.Contents || format.Mime is MimeParts.Type or MimeParts.Encoding)
            return inner;

        var outer = wrapper == Wrapper.Gzip
            ? DescribeGzip(sample.AsSpan(0, length), complete)
            : new Classification("zlib compressed data", "application/zlib", CharacterSet.Binary);
        return format.Mime == MimeParts.Both
            ? $"{inner} compressed-encoding={outer.Render(format.Mime)}"
            : $"{inner} ({outer.Description})";

        string DescribeContents()
        {
            token.ThrowIfCancellationRequested();
            if (wrapper == Wrapper.Gzip && length <= 10)
                return DecodeError("File too short");

            using var source = new MemoryStream(sample, 0, length, writable: false);
            using Stream inflater = wrapper == Wrapper.Gzip
                ? new GZipStream(source, CompressionMode.Decompress)
                : new ZLibStream(source, CompressionMode.Decompress);
            var count = 0;
            try
            {
                while (count < decoded.Length)
                {
                    token.ThrowIfCancellationRequested();
                    var read = inflater.Read(decoded.AsSpan(count));
                    if (read == 0)
                        break;
                    count += read;
                }
            }
            catch (InvalidDataException)
            {
                return DecodeError("invalid compressed data");
            }
            token.ThrowIfCancellationRequested();
            var entire = complete && count <= SampleSize;
            var bytes = decoded.AsSpan(0, Math.Min(count, SampleSize));
            var signature = FileContentDetector.Detect(bytes);
            var content = Identify("", stdin: true, bytes, signature, entire);
            if (format.Mime != MimeParts.None || !entire)
                return content.Render(format.Mime);
            if (count == 1)
                return "very short file (no magic)";
            if (content.MediaType == "text/plain" && content.Charset is CharacterSet.Ascii or CharacterSet.Utf8)
            {
                if (bytes.IndexOfAny((byte)'\n', (byte)'\r') < 0)
                    return content.Description + ", with no line terminators";
                if (bytes.IndexOf("\r\n"u8) >= 0)
                    return content.Description + ", with CRLF line terminators";
            }
            return content.Description;
        }

        string DecodeError(string detail) => format.Mime == MimeParts.None
            ? $"ERROR:[zlib: {detail}]"
            : "application/x-decompression-error-zlib-" + detail.Replace(' ', '-');
    }

    private static Classification DescribeGzip(ReadOnlySpan<byte> bytes, bool complete)
    {
        if (bytes.Length < 4)
            return new("data", "application/octet-stream", CharacterSet.Binary);
        var text = new StringBuilder("gzip compressed data");
        if (bytes.Length >= 10)
        {
            // A stored name is descriptive metadata only. Never resolve it as a path.
            if ((bytes[3] & 12) == 8)
            {
                var length = bytes[10..].IndexOf((byte)0);
                if (length is > 0 and <= 255 && !bytes.Slice(10, length).ContainsAnyExceptInRange((byte)32, (byte)126))
                    text.Append(", was \"").Append(Encoding.ASCII.GetString(bytes.Slice(10, length))).Append('"');
            }
            var mtime = BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]);
            if (mtime != 0)
                text.Append(", last modified: ").Append(GnuDateFormatting.Format(
                    DateTimeOffset.FromUnixTimeSeconds(mtime), "%a %b %e %H:%M:%S %Y"));
            if (bytes[8] == 2)
                text.Append(", max compression");
            else if (bytes[8] == 4)
                text.Append(", max speed");
            if (bytes[9] == 3)
                text.Append(", from Unix");
            else if (bytes[9] == 0)
                text.Append(", from FAT filesystem (MS-DOS, OS/2, NT)");
            if (complete && bytes.Length >= 20)
                text.Append(FormattableString.Invariant(
                    $", original size modulo 2^32 {BinaryPrimitives.ReadUInt32LittleEndian(bytes[^4..])}"));
        }
        return new(text.ToString(), "application/gzip", CharacterSet.Binary);
    }
}
