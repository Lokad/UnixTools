using System.Buffers.Binary;
using System.IO.Compression;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class UnzipIntegrityTests
{
    [Theory]
    [InlineData("-tq")]
    [InlineData("-tqq")]
    [InlineData("-p")]
    [InlineData("-q")]
    public async Task CorruptStoredMemberDeliversItsBytesAndReportsBadCrc(string mode)
    {
        var host = new MockFileSystem();
        host.AddFile("/t.zip", ZipTestHelpers.BadCrcArchive());

        Assert.Equal(2, await RunAsync(host, mode));
        Assert.Contains("bad CRC for a", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(mode == "-p" ? "X" : "", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(mode == "-q", host.FileExists("/a"));
        if (mode == "-q")
            Assert.Equal("X", host.ReadFile("/a"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(CompressionLevel.NoCompression, false)]
    [InlineData(CompressionLevel.Optimal, false)]
    [InlineData(CompressionLevel.Optimal, true)]
    public async Task VerifyMultiBufferPayloadBeforeMovingToNextEntry(CompressionLevel level, bool badCrc)
    {
        var payload = new string('z', 140_000);
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var source = archive.CreateEntry("long", level).Open())
                source.Write(System.Text.Encoding.ASCII.GetBytes(payload));
            using var next = archive.CreateEntry("next").Open();
            next.Write("after"u8);
        }

        var bytes = buffer.ToArray();
        if (badCrc)
            bytes[bytes.AsSpan().IndexOf("PK\x01\x02"u8) + 16] ^= 1;
        var host = new MockFileSystem();
        host.AddFile("/t.zip", bytes);

        Assert.Equal(badCrc ? 2 : 0, await RunAsync(host, "-p"));
        Assert.Equal(payload + "after", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(badCrc ? "unzip: bad CRC for long\n" : "", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(10, 8)] // method differs from local header
    [InlineData(20, 2)] // payload crosses into central directory
    [InlineData(24, 0)] // declared length shorter than stored payload
    [InlineData(42, 3)] // invalid local header offset
    public async Task InvalidStoredMemberFailsBeforeOverwriting(int position, byte value)
    {
        var archive = ZipTestHelpers.BadCrcArchive();
        var directory = archive.AsSpan().IndexOf("PK\x01\x02"u8);
        archive[directory + position] = value;
        var host = new MockFileSystem();
        host.AddFile("/t.zip", archive);
        host.AddFile("/a", "old");

        Assert.Equal(2, await RunAsync(host, "-qo"));
        Assert.Equal("old", host.ReadFile("/a"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Zip64OffsetLocatesPayloadAndChecksCrc()
    {
        var archive = ZipTestHelpers.BadCrcArchive();
        var central = archive.AsSpan().IndexOf("PK\x01\x02"u8);
        var end = central + 47;
        byte[] zip64 = [..archive[..end], 1, 0, 8, 0, ..new byte[8], ..archive[end..]];
        BinaryPrimitives.WriteUInt32LittleEndian(zip64.AsSpan(central + 42), uint.MaxValue);
        zip64[central + 30] = 12;
        zip64[end + 12 + 12] += 12;
        var host = new MockFileSystem();
        host.AddFile("/t.zip", zip64);

        Assert.Equal(2, await RunAsync(host, "-p"));
        Assert.Equal("X", host.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("bad CRC", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    private static Task<int> RunAsync(MockFileSystem host, string mode) =>
        Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", mode, "t.zip")))
            .ExecuteAsync(host, CancellationToken.None);
}
