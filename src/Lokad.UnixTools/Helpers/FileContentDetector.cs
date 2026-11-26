using System;

namespace Lokad.UnixTools.Helpers;

/// <summary>Formats with deterministic leading-byte signatures recognized by platform file tools.</summary>
public enum FileContentKind
{
    /// <summary>No supported leading-byte signature was found.</summary>
    Unknown = 0,

    /// <summary>Portable Network Graphics image data.</summary>
    Png,

    /// <summary>JPEG image data.</summary>
    Jpeg,

    /// <summary>GIF87a or GIF89a image data.</summary>
    Gif,

    /// <summary>WebP image data in a RIFF container.</summary>
    WebP,

    /// <summary>Portable Document Format data.</summary>
    Pdf,

    /// <summary>Gzip-compressed data.</summary>
    Gzip,

    /// <summary>Bzip2-compressed data.</summary>
    Bzip2,

    /// <summary>XZ-compressed data.</summary>
    Xz,

    /// <summary>Zip archive data.</summary>
    Zip,

    /// <summary>Apache Parquet columnar data.</summary>
    Parquet,

    /// <summary>OLE compound-document data.</summary>
    OleCompoundDocument,

    /// <summary>SQLite 3 database data.</summary>
    Sqlite
}

/// <summary>Classifies well-known binary formats from frozen leading-byte signatures.</summary>
public static class FileContentDetector
{
    /// <summary>
    /// Returns the recognized leading-byte format, or <see cref="FileContentKind.Unknown"/>
    /// for empty, truncated, or unrecognized signatures. Only the supplied leading bytes
    /// are inspected; no I/O, filename, or text/extension inference is performed. Callers
    /// remain responsible for validating the complete file before interpreting its contents.
    /// </summary>
    public static FileContentKind Detect(ReadOnlySpan<byte> content)
    {
        if (content.StartsWith(PngSignature))
            return FileContentKind.Png;
        if (content.StartsWith(JpegSignature))
            return FileContentKind.Jpeg;
        if (content.StartsWith("GIF87a"u8) || content.StartsWith("GIF89a"u8))
            return FileContentKind.Gif;
        if (content.Length >= 12 && content.StartsWith("RIFF"u8) && content[8..].StartsWith("WEBP"u8))
            return FileContentKind.WebP;
        if (content.StartsWith("%PDF-"u8))
            return FileContentKind.Pdf;
        if (content.StartsWith(GzipSignature))
            return FileContentKind.Gzip;
        if (content.StartsWith("BZh"u8))
            return FileContentKind.Bzip2;
        if (content.StartsWith(XzSignature))
            return FileContentKind.Xz;
        if (IsZip(content))
            return FileContentKind.Zip;
        if (content.StartsWith("PAR1"u8))
            return FileContentKind.Parquet;
        if (content.StartsWith(OleCompoundDocumentSignature))
            return FileContentKind.OleCompoundDocument;
        if (content.StartsWith("SQLite format 3\0"u8))
            return FileContentKind.Sqlite;

        return FileContentKind.Unknown;

        static bool IsZip(ReadOnlySpan<byte> candidate) =>
            candidate.Length >= 4
            && candidate[0] == (byte)'P'
            && candidate[1] == (byte)'K'
            && ((candidate[2] == 3 && candidate[3] == 4)
                || (candidate[2] == 5 && candidate[3] == 6)
                || (candidate[2] == 7 && candidate[3] == 8));
    }

    private static ReadOnlySpan<byte> PngSignature =>
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    private static ReadOnlySpan<byte> JpegSignature => [0xFF, 0xD8, 0xFF];

    private static ReadOnlySpan<byte> GzipSignature => [0x1F, 0x8B];

    private static ReadOnlySpan<byte> XzSignature => [0xFD, 0x37, 0x7A, 0x58, 0x5A, 0x00];

    private static ReadOnlySpan<byte> OleCompoundDocumentSignature =>
        [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

}
