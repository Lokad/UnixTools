using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed class TarMetadataLimitTests
{
    [Fact]
    public async Task IgnoreZerosStillAdmitsTheNextMetadataBlock()
    {
        var governor = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(1024 * 1024);
        using var input = new MemoryStream();
        input.Write(new byte[RecordBytes * 3]);
        input.Write(CreateHeader('L', MetadataBlockBytes, false));
        input.Position = 0;
        using (var reader = new TarMetadataReader(input, governor, ignoreZeros: true))
            await Assert.ThrowsAsync<Lokad.UnixTools.Hosting.Memory.MemoryBudgetExceededException>(
                () => reader.GetNextEntryAsync(CancellationToken.None).AsTask());
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Fact]
    public async Task IgnoreZerosRejectsPartialHeadersAfterEndMarkers()
    {
        var host = new MockFileSystem();
        host.AddFile("/t", new byte[RecordBytes * 3 + 1]);
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", "-itf", "t")));
        Assert.NotEqual(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.NotEmpty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1024)]
    public async Task SeekablePaxSizeOverrideKeepsFollowingMetadataGuard(long headerSize)
    {
        using var bytes = new MemoryStream();
        WriteRecord(bytes, 'x', "12 size=512\n"u8.ToArray());
        bytes.Write(CreateHeader('0', headerSize, false));
        bytes.Write(CreateHeader('L', MetadataBlockBytes + 1, false));
        bytes.Write(CreateHeader('K', MetadataBlockBytes + 1, false));
        bytes.Position = 0;
        using var reader = new TarMetadataReader(bytes, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(8 * 1024 * 1024));
        Assert.Equal(512, (await reader.GetNextEntryAsync(CancellationToken.None))?.Length);
        await Assert.ThrowsAsync<Lokad.UnixTools.Hosting.Memory.MemoryBudgetExceededException>(
            () => reader.GetNextEntryAsync(CancellationToken.None).AsTask());
    }

    private const int RecordBytes = 512;
    private const int MetadataBlockBytes = 1024 * 1024;

    [Theory]
    [InlineData('x', false, false, false, "-tf")]
    [InlineData('g', false, false, true, "-xf")]
    [InlineData('L', false, false, false, "-xf")]
    [InlineData('K', false, false, true, "-tf")]
    [InlineData('x', true, true, true, "-xzf")]
    [InlineData('g', true, true, false, "-tzf")]
    [InlineData('L', true, true, true, "-tzf")]
    [InlineData('K', true, true, false, "-xzf")]
    public async Task OversizedHeader_IsRejectedBeforeReadingMetadata(
        char type, bool binarySize, bool gzip, bool stdin, string options)
    {
        // No payload is needed to trigger the old allocation. Keep the advertised
        // size small enough that a regression is safe in the test process.
        var bytes = CreateHeader(type, MetadataBlockBytes + 1, binarySize);
        const long MemoryBudgetBytes = 8L * 1024 * 1024 + 1024;
        var host = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(MemoryBudgetBytes) };
        if (stdin)
            host.SetStandardInputBytes(gzip ? Compress(bytes) : bytes);
        else
            host.AddFile("/archive.tar", gzip ? Compress(bytes) : bytes);
        var errorDescriptor = new FileDescriptor(9);
        var command = Assert.IsType<Tar>(Tar.TryParse(new CommandInvocation(
            "tar", [ShellValue.FromText(options), ShellValue.FromText(stdin ? "-" : "/archive.tar"), ShellValue.FromText("unselected")], currentDirectory: ShellPath.Root, [],
            FileDescriptor.StdIn, FileDescriptor.StdOut, errorDescriptor)));

        Assert.Equal(1, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("shared memory budget exhausted", host.GetOutput(errorDescriptor));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
        if (!gzip)
            Assert.Equal(1, host.ReadCallCount);
        if (stdin)
            Assert.False((await host.ReadBytesAsync(FileDescriptor.StdIn, new byte[1], CancellationToken.None)).IsError);
    }

    [Theory]
    [InlineData('x', false)]
    [InlineData('g', false)]
    [InlineData('L', true)]
    [InlineData('K', true)]
    public async Task MetadataBlock_ExactLimitIsAccepted(char type, bool binarySize)
    {
        using var bytes = new MemoryStream();
        var payload = type is 'x' or 'g' ? CreatePaxPayload(MetadataBlockBytes) : new byte[MetadataBlockBytes];
        // The exact-limit payload is already aligned to a complete TAR record.
        bytes.Write(CreateHeader(type, payload.Length, binarySize));
        bytes.Write(payload);
        WriteRecord(bytes, '0', "payload"u8.ToArray());
        bytes.Write(new byte[RecordBytes * 2]);
        var host = new MockFileSystem();
        host.AddFile("/archive.tar", bytes.ToArray());
        var command = Assert.IsType<Tar>(Tar.TryParse(ZipTestHelpers.Invocation(
            "tar", "-tf", "/archive.tar")));

        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MetadataBudget_IsSharedAcrossEntries(bool exceedsLimit)
    {
        using var bytes = new MemoryStream();
        var payload = CreatePaxPayload(MetadataBlockBytes);
        for (var i = 0; i < 4; i++)
        {
            WriteRecord(bytes, 'x', payload);
            WriteRecord(bytes, '0', []);
        }
        if (exceedsLimit)
            bytes.Write(CreateHeader('L', MetadataBlockBytes, false));
        else
            bytes.Write(new byte[RecordBytes * 2]);
        // Four metadata blocks, reader growth rounded to 64 KiB, and the archive sniff buffer.
        const long MemoryBudgetBytes = 32L * 1024 * 1024 + 64 * 1024 + RecordBytes;
        var host = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(MemoryBudgetBytes) };
        host.AddFile("/archive.tar", bytes.ToArray());
        var command = Assert.IsType<Tar>(Tar.TryParse(ZipTestHelpers.Invocation("tar", "-tf", "/archive.tar")));

        Assert.Equal(exceedsLimit ? 1 : 0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("entry\nentry\nentry\nentry\n", host.GetOutput(FileDescriptor.StdOut));
        if (exceedsLimit)
            Assert.Contains("shared memory budget exhausted", host.GetOutput(FileDescriptor.StdErr));
        else
            Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(0, "-xf")]
    [InlineData(1024, "-tf")]
    public async Task PaxSizeOverride_PreservesPayloadAndChecksFollowingHeader(long headerSize, string options)
    {
        var fakeHeader = CreateHeader('L', MetadataBlockBytes + 1, false);
        using var bytes = new MemoryStream();
        WriteRecord(bytes, 'x', "12 size=512\n"u8.ToArray());
        bytes.Write(CreateHeader('0', headerSize, false));
        bytes.Write(fakeHeader); // These bytes belong to the file, not a metadata header.
        bytes.Write(CreateHeader('K', MetadataBlockBytes + 1, false));
        const long MemoryBudgetBytes = 8L * 1024 * 1024;
        var host = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(MemoryBudgetBytes) };
        host.AddFile("/archive.tar", bytes.ToArray());
        var command = Assert.IsType<Tar>(Tar.TryParse(ZipTestHelpers.Invocation("tar", options, "/archive.tar")));

        Assert.Equal(1, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("shared memory budget exhausted", host.GetOutput(FileDescriptor.StdErr));
        if (options == "-xf")
            Assert.Equal(fakeHeader, host.ReadFileBytes("/entry"));
        else
            Assert.Equal("entry\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OrdinaryPayload_LargerThanMetadataBudgetStillStreams(bool gzip)
    {
        using var bytes = new MemoryStream();
        var payload = new byte[5 * 1024 * 1024 + 123];
        CreateHeader('x', MetadataBlockBytes + 1, false).CopyTo(payload, 0);
        WriteRecord(bytes, '0', payload);
        WriteRecord(bytes, 'x', "12 size=512\n14 path=after\n"u8.ToArray());
        WriteRecord(bytes, '0', new byte[RecordBytes]);
        bytes.Write(new byte[RecordBytes * 2]);
        var host = new MockFileSystem();
        host.AddFile("/archive.tar", gzip ? Compress(bytes.ToArray()) : bytes.ToArray());
        var command = Assert.IsType<Tar>(Tar.TryParse(ZipTestHelpers.Invocation(
            "tar", gzip ? "-xzf" : "-xf", "/archive.tar")));

        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(payload, host.ReadFileBytes("/entry"));
        Assert.Equal(new byte[RecordBytes], host.ReadFileBytes("/after"));
        Assert.InRange(host.MaximumOpenFileAppendLength, 1, 128 * 1024);
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(RecordBytes)]
    [InlineData(RecordBytes + 1)]
    public async Task TruncatedMetadata_ReturnsErrorAndClosesArchive(int bytesAvailable)
    {
        var bytes = new byte[bytesAvailable];
        CreateHeader('x', 32, false).AsSpan(0, Math.Min(RecordBytes, bytesAvailable)).CopyTo(bytes);
        var host = new MockFileSystem();
        host.AddFile("/archive.tar", bytes);
        var command = Assert.IsType<Tar>(Tar.TryParse(ZipTestHelpers.Invocation("tar", "-tf", "/archive.tar")));

        Assert.Equal(1, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.StartsWith("tar: ", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public async Task ReadFailureOrCancellation_ClosesOwnedDescriptors(bool metadata, bool cancel)
    {
        using var cancellation = new CancellationTokenSource();
        using var bytes = new MemoryStream();
        WriteRecord(bytes, metadata ? 'x' : '0', metadata ? CreatePaxPayload(128) : new byte[128]);
        var host = new MockFileSystem();
        host.AddFile("/archive.tar", bytes.ToArray());
        host.BeforeRead = () =>
        {
            if (host.ReadCallCount == 2)
            {
                if (cancel)
                    cancellation.Cancel();
                else
                    throw new IOException("read failed");
            }
        };
        var command = Assert.IsType<Tar>(Tar.TryParse(ZipTestHelpers.Invocation("tar", "-xf", "/archive.tar")));

        if (cancel)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => command.ExecuteAsync(host, cancellation.Token));
        else
        {
            Assert.Equal(1, await command.ExecuteAsync(host, cancellation.Token));
            Assert.Contains("read failed", host.GetOutput(FileDescriptor.StdErr));
        }
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidBinaryMetadataSize_ReturnsDiagnostic(bool negative)
    {
        var bytes = CreateHeader('x', 1, true);
        if (negative)
            bytes.AsSpan(124, 12).Fill(0xff);
        else
            bytes[125] = 1; // A positive 88-bit value that cannot fit in Int64.
        var host = new MockFileSystem();
        host.AddFile("/archive.tar", bytes);
        var command = Assert.IsType<Tar>(Tar.TryParse(ZipTestHelpers.Invocation("tar", "-tf", "/archive.tar")));

        Assert.Equal(1, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("invalid TAR metadata size", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(1, host.ReadCallCount);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task ShortReads_PreserveHeaderAndPaddingBoundaries()
    {
        using var bytes = new MemoryStream();
        WriteRecord(bytes, 'x', CreatePaxPayload(128));
        WriteRecord(bytes, '0', "payload"u8.ToArray());
        bytes.Write(new byte[RecordBytes * 2]);
        using var source = new ShortReadStream(bytes.ToArray());
        const long MemoryBudgetBytes = 128L * 1024 * 1024;
        using var reader = new TarMetadataReader(source, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(MemoryBudgetBytes));

        var entry = await reader.GetNextEntryAsync(CancellationToken.None);
        Assert.NotNull(entry);
        using var output = new MemoryStream();
        await Assert.IsAssignableFrom<Stream>(entry.DataStream).CopyToAsync(output);
        Assert.Equal("payload"u8.ToArray(), output.ToArray());
        Assert.Null(await reader.GetNextEntryAsync(CancellationToken.None));
    }

    private static byte[] CreateHeader(char type, long size, bool binarySize)
    {
        var header = new byte[RecordBytes];
        "entry"u8.CopyTo(header);
        if (binarySize)
        {
            header[124] = 0x80;
            BinaryPrimitives.WriteInt64BigEndian(header.AsSpan(128, 8), size);
        }
        else
            Encoding.ASCII.GetBytes(Convert.ToString(size, 8).PadLeft(11, '0')).CopyTo(header, 124);
        header[156] = (byte)type;
        (type is 'L' or 'K' ? "ustar  \0"u8 : "ustar\000"u8).CopyTo(header.AsSpan(257));
        header.AsSpan(148, 8).Fill((byte)' ');
        var checksum = 0;
        foreach (var value in header)
            checksum += value;
        Encoding.ASCII.GetBytes(Convert.ToString(checksum, 8).PadLeft(6, '0')).CopyTo(header, 148);
        header[154] = 0;
        return header;
    }

    private static byte[] CreatePaxPayload(int length)
    {
        var bytes = new byte[length];
        bytes.AsSpan().Fill((byte)'x');
        Encoding.ASCII.GetBytes($"{length} comment=").CopyTo(bytes, 0);
        bytes[^1] = (byte)'\n';
        return bytes;
    }

    private static void WriteRecord(Stream output, char type, byte[] payload)
    {
        output.Write(CreateHeader(type, payload.Length, false));
        output.Write(payload);
        output.Write(new byte[(RecordBytes - payload.Length % RecordBytes) % RecordBytes]);
    }

    private static byte[] Compress(byte[] bytes)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
            gzip.Write(bytes);
        return output.ToArray();
    }

    private sealed class ShortReadStream(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken) =>
            base.ReadAsync(buffer[..Math.Min(7, buffer.Length)], cancellationToken);
    }
}
