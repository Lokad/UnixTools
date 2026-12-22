using System.IO.Compression;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class ZipTextTests
{
    [Theory]
    [InlineData("-l", true)]
    [InlineData("-l -l", true)]
    [InlineData("-ll", false)]
    [InlineData("-ll -ll", false)]
    [InlineData("-l -ll", false)]
    [InlineData("-ll -l", true)]
    [InlineData("-qlll", true)]
    [InlineData("-llll", false)]
    [InlineData("--to-crlf -ll --to-crlf", true)]
    [InlineData("--from-crlf -l --from-crlf", false)]
    [InlineData("-ddllq", false)]
    [InlineData("-qlln.ll", false)]
    [InlineData("-x*ll -l", true)]
    public async Task TokenizeBeforeResolvingConversion(string flags, bool expand)
    {
        var actual = await ConvertAsync(flags, "A\nB\r\nC\rD"u8.ToArray());
        Assert.Equal(expand ? "A\r\nB\r\r\nC\rD"u8.ToArray() : "A\nB\nC\rD"u8.ToArray(), actual);
    }

    [Theory]
    [InlineData("-ll", "a\r\nb\r", "a\nb")]
    [InlineData("-ll", "a\r\n\u001a\u001a", "a\n\u001a")]
    [InlineData("-ll", "a\r\r\nb", "a\r\nb")]
    [InlineData("-ll", "a\r\n\0", "a\r\n\0")]
    [InlineData("-ll", "\r\n", "\r\n")]
    [InlineData("-l", "a\n\u001a", "a\r\n\u001a")]
    [InlineData("-l", "\n\t\n", "\n\t\n")]
    [InlineData("-l", "a\n\u001b", "a\r\n\u001b")]
    [InlineData("-l", "a\n\u001c", "a\n\u001c")]
    public async Task ConversionHandlesControlBytes(string flags, string source, string expected) =>
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(expected),
            await ConvertAsync(flags, System.Text.Encoding.UTF8.GetBytes(source)));

    [Theory]
    [InlineData("-ll", 65535)]
    [InlineData("-0ll", 16383)]
    public async Task ConversionSpansHostAndSamplingBoundaries(string flags, int block)
    {
        var prefix = Enumerable.Repeat((byte)0xff, block - 1).ToArray();
        byte[] source = [..prefix, .."\r\nA\rB\r\nZ"u8];
        Assert.Equal((byte[])[..prefix, .."\nA\rB\nZ"u8], await ConvertAsync(flags, source));
        source[block - 2] = 0;
        Assert.Equal(source, await ConvertAsync(flags, source));
    }

    [Fact]
    public async Task ExpansionFitsOneSharedBufferAndResetsBinaryDetectionBetweenMembers()
    {
        var files = new MockFileSystem();
        files.AddFile("/binary", "a\n\0");
        files.SetStandardInput("a" + new string('\n', 90000));
        var host = new TestOperationVisitor([]) { FileHost = files };
        var zip = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "-l", "t.zip", "binary", "-")));
        Assert.Equal(0, await zip.ExecuteAsync(host, CancellationToken.None));
        using var archive = new ZipArchive(new MemoryStream(files.ReadFileBytes("/t.zip")));
        Assert.Equal(3, archive.Entries[0].Length);
        Assert.Equal(180001, archive.Entries[1].Length);
        Assert.DoesNotContain(FileDescriptor.StdIn, host.ClosedDescriptors);
        Assert.Equal(0, files.OpenFileCount);
    }

    [Fact]
    public async Task ConversionRequiresAdmissionBeforeOutput()
    {
        var budget = new Hosting.Memory.MemoryGovernor(65535);
        var host = new MockFileSystem { MemoryBudget = budget };
        var zip = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "-ll", "out.zip", "-")));
        Assert.Equal(1, await zip.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("memory budget", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.ReadCallCount);
        Assert.False(host.FileExists("/out.zip"));
        Assert.Equal(0, budget.ReservedBytes);
    }

    private static async Task<byte[]> ConvertAsync(string flags, byte[] input)
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = 17 };
        host.AddFile("/a", input);
        var zip = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", [..flags.Split(' '), "t.zip", "a"])));
        Assert.Equal(0, await zip.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
        using var archive = new ZipArchive(new MemoryStream(host.ReadFileBytes("/t.zip")));
        using var content = Assert.Single(archive.Entries).Open();
        using var result = new MemoryStream();
        await content.CopyToAsync(result);
        return result.ToArray();
    }
}
