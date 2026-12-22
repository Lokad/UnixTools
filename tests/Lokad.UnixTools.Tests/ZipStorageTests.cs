using System.Buffers.Binary;
using System.IO.Compression;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class ZipStorageTests
{
    [Theory]
    [InlineData("-n .txt -n .bin", 8, 0)]
    [InlineData("-n.bin --suffixes=.txt", 0, 8)]
    [InlineData("-n .txt -n .bin -n .txt", 0, 8)]
    [InlineData("-qn .txt:.bin", 0, 0)]
    [InlineData("-n txt;bin", 0, 0)]
    [InlineData("-n .TXT", 8, 8)]
    [InlineData("-n .txt -9", 8, 8)]
    [InlineData("-9 -n .txt", 8, 8)]
    [InlineData("-9 -n .txt -1", 0, 8)]
    [InlineData("-1 -n .txt -9", 8, 8)]
    [InlineData("-9 -n .txt -0 -9", 0, 0)]
    [InlineData("-n.dd:.txt -X -X", 0, 8)]
    [InlineData("-n.zipx:.bin --strip-extra", 8, 0)]
    public async Task StoreByFinalSuffixAndLevel(string flags, int text, int binary)
    {
        var host = new MockFileSystem();
        host.AddFile("/a.txt", new string('A', 1024));
        host.AddFile("/b.bin", new string('B', 1024));
        await RunAsync(host, [..flags.Split(' '), "t.zip", "a.txt", "b.bin"]);
        var archive = host.ReadFileBytes("/t.zip");
        VerifyHeaders(archive, [text, binary]);
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-X", 0)]
    [InlineData("-n :", 8)]
    [InlineData("-9", 8)]
    public async Task DefaultsCanBeClearedAndRetainedMethodsSurviveUpdate(string flags, int method)
    {
        var host = new MockFileSystem();
        host.AddFile("/a.zip", new string('a', 2048));
        host.AddFile("/b.txt", new string('b', 2048));
        await RunAsync(host, [..flags.Split(' '), "t.zip", "a.zip"]);
        var original = host.ReadFileBytes("/t.zip");
        VerifyHeaders(original, [method]);
        host.AddFile("/t.zip", WithOptionalFields(original));
        await RunAsync(host, ["-X", "-n", ".txt:.zip", "t.zip", "b.txt"]);
        var updated = host.ReadFileBytes("/t.zip");
        VerifyHeaders(updated, [method, 0]);
        using var directory = new ZipArchive(new MemoryStream(updated));
        using var reader = new StreamReader(directory.Entries[0].Open());
        Assert.Equal(new string('a', 2048), await reader.ReadToEndAsync());
    }

    private static async Task RunAsync(MockFileSystem host, string[] arguments)
    {
        var zip = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", arguments)));
        Assert.Equal(0, await zip.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(0, host.OpenFileCount);
    }

    private static void VerifyHeaders(byte[] bytes, int[] methods)
    {
        var central = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(bytes.Length - 6));
        foreach (var method in methods)
        {
            var local = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(central + 42));
            Assert.Equal(method, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(central + 10)));
            Assert.Equal(method, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(local + 8)));
            Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(central + 30)));
            Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(local + 28)));
            central += 46 + BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(central + 28));
        }
        Assert.Equal(bytes.Length - 22, central);
    }

    // One entry, no comment. Insert a private extra field after both names.
    private static byte[] WithOptionalFields(byte[] original)
    {
        byte[] field = [0xfe, 0xca, 1, 0, 42];
        var localEnd = 30 + BinaryPrimitives.ReadUInt16LittleEndian(original.AsSpan(26));
        var end = original.Length - 22;
        var central = BinaryPrimitives.ReadInt32LittleEndian(original.AsSpan(end + 16));
        byte[] result = [..original[..localEnd], ..field, ..original[localEnd..end], ..field, ..original[end..]];
        result[28] = result[central + field.Length + 30] = (byte)field.Length;
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(result.Length - 6), central + field.Length);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(result.Length - 10), end - central + field.Length);
        return result;
    }
}
