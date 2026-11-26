using Lokad.UnixTools.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed class FileContentDetectorTests
{
    [Fact]
    public void RecognizesEverySupportedSignature()
    {
        foreach (var testCase in SignatureCases())
            Assert.Equal(testCase.Kind, FileContentDetector.Detect(testCase.Signature));

        Assert.Equal(FileContentKind.Unknown, FileContentDetector.Detect("plain text"u8));
    }

    [Fact]
    public void EverySignatureTruncationRemainsUnknown()
    {
        foreach (var testCase in SignatureCases())
        {
            for (var length = 0; length < testCase.Signature.Length; length++)
            {
                var actual = FileContentDetector.Detect(testCase.Signature.AsSpan(0, length));
                Assert.True(
                    actual == FileContentKind.Unknown,
                    $"{testCase.Kind} prefix of length {length} was classified as {actual}.");
            }
        }
    }

    [Fact]
    public void EverySignificantSignatureByteRejectsOneByteMutation()
    {
        foreach (var testCase in SignatureCases())
        {
            foreach (var offset in testCase.SignificantOffsets)
            {
                var mutation = (byte[])testCase.Signature.Clone();
                mutation[offset] ^= 0x01;

                var actual = FileContentDetector.Detect(mutation);
                Assert.True(
                    actual == FileContentKind.Unknown,
                    $"{testCase.Kind} mutation at offset {offset} was classified as {actual}.");
            }
        }
    }

    private static SignatureCase[] SignatureCases()
    {
        return
        [
            Contiguous(FileContentKind.Png, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]),
            Contiguous(FileContentKind.Jpeg, [0xFF, 0xD8, 0xFF]),
            Contiguous(FileContentKind.Gif, "GIF87a"u8.ToArray()),
            Contiguous(FileContentKind.Gif, "GIF89a"u8.ToArray()),
            new(FileContentKind.WebP, "RIFF\0\0\0\0WEBP"u8.ToArray(), [0, 1, 2, 3, 8, 9, 10, 11]),
            Contiguous(FileContentKind.Pdf, "%PDF-"u8.ToArray()),
            Contiguous(FileContentKind.Gzip, [0x1F, 0x8B]),
            Contiguous(FileContentKind.Bzip2, "BZh"u8.ToArray()),
            Contiguous(FileContentKind.Xz, [0xFD, 0x37, 0x7A, 0x58, 0x5A, 0x00]),
            Contiguous(FileContentKind.Zip, [0x50, 0x4B, 0x03, 0x04]),
            Contiguous(FileContentKind.Zip, [0x50, 0x4B, 0x05, 0x06]),
            Contiguous(FileContentKind.Zip, [0x50, 0x4B, 0x07, 0x08]),
            Contiguous(FileContentKind.Parquet, "PAR1"u8.ToArray()),
            Contiguous(
                FileContentKind.OleCompoundDocument,
                [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]),
            Contiguous(FileContentKind.Sqlite, "SQLite format 3\0"u8.ToArray()),
        ];

        static SignatureCase Contiguous(FileContentKind kind, byte[] signature) =>
            new(kind, signature, Enumerable.Range(0, signature.Length).ToArray());
    }

    private sealed record SignatureCase(
        FileContentKind Kind,
        byte[] Signature,
        int[] SignificantOffsets);
}
