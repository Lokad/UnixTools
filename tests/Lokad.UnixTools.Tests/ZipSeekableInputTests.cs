using System;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Xunit;

namespace Lokad.UnixTools.Tests;

public sealed class ZipSeekableInputTests
{
    [Fact]
    public async Task DirectoryValidationDoesNotBufferPayloadsAndLeavesInputOpen()
    {
        using var source = new MemoryStream();
        using (var writer = new ZipArchive(source, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var output = writer.CreateEntry("large.bin", CompressionLevel.NoCompression).Open();
            output.Write(new byte[4 * 1024 * 1024]);
        }
        var memory = new MemoryGovernor(256 * 1024);
        using (var input = await ZipArchiveInput.OpenAsync(source, memory, CancellationToken.None))
        using (var zip = new ZipArchive(input.Stream, ZipArchiveMode.Read, leaveOpen: true))
            Assert.Equal(4 * 1024 * 1024, Assert.Single(zip.Entries).Length);
        Assert.True(source.CanRead);
        Assert.InRange(memory.PeakBytes, 1, 256 * 1024);
        Assert.Equal(0, memory.ReservedBytes);
    }
}
