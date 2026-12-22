using System.Buffers;
using System.Text;
using System.Text.Json;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tools;

public sealed partial class FileInspection
{
    private enum CharacterSet { Binary, Ascii, Utf8, Utf16Le, Utf16Be, Unknown8Bit }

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
                CharacterSet.Unknown8Bit => "unknown-8bit",
                CharacterSet.Utf8 => "utf-8",
                CharacterSet.Utf16Le => "utf-16le",
                CharacterSet.Utf16Be => "utf-16be",
                _ => "binary"
            };
            return parts == MimeParts.Encoding ? encoding : $"{MediaType}; charset={encoding}";
        }
    }

    private Classification Identify(string name, bool stdin, ReadOnlySpan<byte> sample,
        FileContentKind signature, bool complete)
    {
        if (sample.IsEmpty)
            return new("empty", stdin ? "application/x-empty" : "inode/x-empty", CharacterSet.Binary);
        var charset = DetectCharacterSet(sample, complete);
        // A signature identifies a candidate. Require the initial 13-byte
        // IHDR chunk declaration before reporting an image.
        if (signature == FileContentKind.Png && !sample[8..].StartsWith("\0\0\0\rIHDR"u8))
        {
            if (complete && sample[8..].IndexOfAnyExcept((byte)0) < 0)
                return new("Non-ISO extended-ASCII text, with CRLF, LF line terminators", "text/plain",
                    sample.Length == 8 ? CharacterSet.Unknown8Bit : CharacterSet.Binary);
            signature = FileContentKind.Unknown;
        }
        if (signature != FileContentKind.Unknown)
        {
            return signature switch
            {
                FileContentKind.Png => new("PNG image data", "image/png", charset),
                FileContentKind.Jpeg => new("JPEG image data", "image/jpeg", charset),
                FileContentKind.Gif => new("GIF image data", "image/gif", charset),
                FileContentKind.WebP => new("Web/P image data", "image/webp", charset),
                FileContentKind.Pdf => new("PDF document", "application/pdf", charset),
                FileContentKind.Gzip => DescribeGzip(sample, complete),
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

        var text = IdentifyText(name, charset, sample, complete);
        return sample.Length == 1 && complete
            ? text with { MediaType = "application/octet-stream", Charset = CharacterSet.Binary }
            : text;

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

    private static Classification IdentifyText(string name, CharacterSet charset, ReadOnlySpan<byte> sample, bool complete)
    {
        var trimmed = sample.TrimStart(" \r\n\t"u8);
        if (complete && trimmed is [(byte)'{' or (byte)'[', ..])
        {
            var documents = CountJsonDocuments(trimmed);
            if (documents == 1)
                return new("JSON text data", "application/json", charset);
            if (documents > 1)
                return new("New Line Delimited JSON text data", "application/x-ndjson", charset);
        }
        if (trimmed.StartsWith("<?xml "u8))
            return new("XML document text", "text/xml", charset);
        if (trimmed.StartsWith("<html"u8) || trimmed.StartsWith("<HTML"u8) ||
            trimmed.StartsWith("<!DOCTYPE html"u8) || trimmed.StartsWith("<!doctype html"u8))
            return new("HTML document text", "text/html", charset);
        if (sample.Contains((byte)',') && LooksTabular(sample, (byte)','))
            return new(charset == CharacterSet.Ascii ? "CSV ASCII text" : "CSV Unicode text, UTF-8 text", "text/csv", charset);
        if (name.EndsWith(".tsv", StringComparison.OrdinalIgnoreCase) && LooksTabular(sample, (byte)'\t'))
            return new("TSV text", "text/tab-separated-values", charset);
        return new(charset == CharacterSet.Ascii ? "ASCII text" : "Unicode text, UTF-8 text", "text/plain", charset);
    }

    private static int CountJsonDocuments(ReadOnlySpan<byte> sample)
    {
        // Validate syntax in place. Never materialize objects or strings.
        var reader = new Utf8JsonReader(sample, new JsonReaderOptions { AllowMultipleValues = true, MaxDepth = 64 });
        var count = 0;
        try
        {
            while (reader.Read())
            {
                if (reader.TokenType is not (JsonTokenType.StartObject or JsonTokenType.StartArray))
                    return 0;
                reader.Skip();
                count++;
            }
            return count;
        }
        catch (JsonException)
        {
            return 0;
        }
    }

    private static bool LooksTabular(ReadOnlySpan<byte> sample, byte separator)
    {
        // Compare complete rows only. Doubled quotes toggle twice and embedded
        // line breaks in quoted fields do not start a new row.
        var quoted = false;
        var rows = 0;
        var separators = 0;
        var expected = 0;
        foreach (var value in sample)
        {
            if (value == '"')
                quoted = !quoted;
            else if (!quoted && value == separator)
                separators++;
            else if (!quoted && value == '\n')
            {
                if (separators == 0 || rows != 0 && separators != expected)
                    return false;
                expected = separators;
                separators = 0;
                rows++;
            }
        }
        return rows >= 2 && !quoted;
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
