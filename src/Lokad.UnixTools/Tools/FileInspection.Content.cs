using System.Buffers;
using System.Text;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tools;

public sealed partial class FileInspection
{
    private enum CharacterSet { Binary, Ascii, Utf8, Utf16Le, Utf16Be }

    private readonly record struct Classification(string Description, string MediaType, CharacterSet Charset)
    {
        public static Classification ForEntry(FilePathKind kind) =>
            new(UnixMetadataFormatting.DescribeKind(kind), kind switch
            {
                FilePathKind.Directory => "inode/directory",
                FilePathKind.SymbolicLink => "inode/symlink",
                FilePathKind.BlockDevice => "inode/blockdevice",
                FilePathKind.CharacterDevice => "inode/chardevice",
                FilePathKind.Fifo => "inode/fifo",
                FilePathKind.Socket => "inode/socket",
                _ => "application/octet-stream"
            }, CharacterSet.Binary);

        public string Render(MimeParts parts)
        {
            if (parts == MimeParts.None)
                return Description;
            if (parts == MimeParts.Type)
                return MediaType;
            var encoding = Charset switch
            {
                CharacterSet.Ascii => "us-ascii",
                CharacterSet.Utf8 => "utf-8",
                CharacterSet.Utf16Le => "utf-16le",
                CharacterSet.Utf16Be => "utf-16be",
                _ => "binary"
            };
            return parts == MimeParts.Encoding ? encoding : $"{MediaType}; charset={encoding}";
        }
    }

    private Classification Identify(string name, bool stdin, ReadOnlySpan<byte> sample, bool complete)
    {
        if (sample.IsEmpty)
            return new("empty", stdin ? "application/x-empty" : "inode/x-empty", CharacterSet.Binary);
        var charset = DetectCharacterSet(sample, complete);
        var signature = FileContentDetector.Detect(sample);
        if (signature != FileContentKind.Unknown)
        {
            return signature switch
            {
                FileContentKind.Png => new("PNG image data", "image/png", charset),
                FileContentKind.Jpeg => new("JPEG image data", "image/jpeg", charset),
                FileContentKind.Gif => new("GIF image data", "image/gif", charset),
                FileContentKind.WebP => new("Web/P image data", "image/webp", charset),
                FileContentKind.Pdf => new("PDF document", "application/pdf", charset),
                FileContentKind.Gzip => new("gzip compressed data", "application/gzip", charset),
                FileContentKind.Bzip2 => new("bzip2 compressed data", "application/x-bzip2", charset),
                FileContentKind.Xz => new("XZ compressed data", "application/x-xz", charset),
                FileContentKind.Zip => new(DescribeZip(name), "application/zip", charset),
                FileContentKind.Parquet => new("Apache Parquet data", "application/vnd.apache.parquet", charset),
                FileContentKind.OleCompoundDocument => new("Composite Document File V2 document", "application/x-ole-storage", charset),
                FileContentKind.Sqlite => new("SQLite 3.x database", "application/vnd.sqlite3", charset),
                _ => throw new InvalidOperationException("Unknown file signature kind.")
            };
        }
        if (sample.Length >= 512 && sample[257..].StartsWith("ustar"u8))
            return new("POSIX tar archive", "application/x-tar", CharacterSet.Binary);
        if (charset == CharacterSet.Utf16Le)
            return new("Unicode text, UTF-16, little-endian text", "text/plain", charset);
        if (charset == CharacterSet.Utf16Be)
            return new("Unicode text, UTF-16, big-endian text", "text/plain", charset);
        if (charset == CharacterSet.Binary)
            return new(_options.DescribeBinaryFile(name), "application/octet-stream", charset);

        // These extension hints apply only to text. A lone byte is too short
        // for file's MIME text detection. Keep its existing descriptive output.
        var text = IdentifyText(name, charset);
        return sample.Length == 1 && complete
            ? text with { MediaType = "application/octet-stream", Charset = CharacterSet.Binary }
            : text;

        static Classification IdentifyText(string fileName, CharacterSet charset)
        {
            if (fileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
                return new("CSV text", "text/csv", charset);
            if (fileName.EndsWith(".tsv", StringComparison.OrdinalIgnoreCase))
                return new("TSV text", "text/tab-separated-values", charset);
            if (fileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                return new("JSON text data", "application/json", charset);
            if (fileName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                return new("XML document text", "text/xml", charset);
            if (fileName.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
                || fileName.EndsWith(".htm", StringComparison.OrdinalIgnoreCase))
                return new("HTML document text", "text/html", charset);
            return new(charset == CharacterSet.Ascii ? "ASCII text" : "Unicode text, UTF-8 text", "text/plain", charset);
        }

        static string DescribeZip(string name)
        {
            if (name.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
                return "Zip archive data, Microsoft Excel .xlsx extension";
            if (name.EndsWith(".docx", StringComparison.OrdinalIgnoreCase))
                return "Zip archive data, Microsoft Word .docx extension";
            if (name.EndsWith(".pptx", StringComparison.OrdinalIgnoreCase))
                return "Zip archive data, Microsoft PowerPoint .pptx extension";
            return "Zip archive data";
        }
    }

    private static CharacterSet DetectCharacterSet(ReadOnlySpan<byte> sample, bool complete)
    {
        if (sample.StartsWith(Utf16LittleEndianBom))
            return CharacterSet.Utf16Le;
        if (sample.StartsWith(Utf16BigEndianBom))
            return CharacterSet.Utf16Be;

        var charset = CharacterSet.Ascii;
        while (!sample.IsEmpty)
        {
            var value = sample[0];
            if (value == 0 || value is < 8 or (>= 14 and < 32))
                return CharacterSet.Binary;
            if (value < 128)
            {
                sample = sample[1..];
                continue;
            }

            charset = CharacterSet.Utf8;
            var status = Rune.DecodeFromUtf8(sample, out _, out var consumed);
            if (status != OperationStatus.Done)
                return !complete && status == OperationStatus.NeedMoreData ? charset : CharacterSet.Binary;
            sample = sample[consumed..];
        }
        return charset;
    }
}
