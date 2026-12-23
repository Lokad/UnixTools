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

    [Fact]
    public void Compression_checks_the_complete_decoded_payload()
    {
        var input = new byte[120000];
        input[^1] = 77;
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
            gzip.Write(input);
        var actual = ArchiveContent.Gzip(buffer.ToArray());
        Assert.Equal(Digest.Of(input), actual);
        input[^1]++;
        Assert.NotEqual(Digest.Of(input), actual);
    }
}
