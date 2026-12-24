using System.Formats.Tar;
using System.IO.Compression;

namespace Lokad.UnixTools.Benchmarks.Tests;

public sealed class ArchiveTests
{
    [Fact]
    public void Member_order_contents_and_kind_survive_header_normalization()
    {
        static Digest Archive(string first, byte value, TarEntryType type, long time)
        {
            using var stream = new MemoryStream();
            using (var tar = new TarWriter(stream, TarEntryFormat.Ustar, leaveOpen: true))
            {
                foreach (var name in new[] { first, first == "a" ? "b" : "a" })
                {
                    using var content = new MemoryStream([value]);
                    var entry = new UstarTarEntry(type, name)
                    {
                        ModificationTime = DateTimeOffset.FromUnixTimeSeconds(time)
                    };
                    if (type == TarEntryType.RegularFile) entry.DataStream = content;
                    tar.WriteEntry(entry);
                }
            }
            return ArchiveContent.Tar(stream.ToArray());
        }

        var expected = Archive("a", 1, TarEntryType.RegularFile, 0);
        Assert.Equal(expected, Archive("a", 1, TarEntryType.RegularFile, 100));
        Assert.NotEqual(expected, Archive("b", 1, TarEntryType.RegularFile, 0));
        Assert.NotEqual(expected, Archive("a", 2, TarEntryType.RegularFile, 0));
        Assert.NotEqual(expected, Archive("a", 1, TarEntryType.Directory, 0));
    }

    [Theory]
    [InlineData(true, "", "discarded")]
    [InlineData(false, "warning", "stderr")]
    public void Invalid_capture_precedes_decompression(bool truncated, string error, string expected)
    {
        var failure = Assert.Throws<InvalidDataException>(() =>
            Outcome.Verify(Output.Gzip, 0, "invalid"u8.ToArray(), System.Text.Encoding.UTF8.GetBytes(error),
                truncated, Effects.None, 0));
        Assert.Contains(expected, failure.Message);
    }

    [Fact]
    public void Compression_checks_the_complete_decoded_payload()
    {
        var input = new byte[120000];
        input[^1] = 77;
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
            gzip.Write(input);
        var check = Outcome.Verify(Output.Gzip, 0, buffer.ToArray(), default, false, Effects.None, 0);
        Assert.Equal(buffer.Length, check.EncodedBytes);
        var actual = check.Result.Stdout;
        Assert.Equal(Digest.Of(input), actual);
        input[^1]++;
        Assert.NotEqual(Digest.Of(input), actual);
    }
}
