using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class UnzipMemoryTests
{
    private const int ArchiveLimit = 128 * 1024;
    private const int EndRecordBytes = 22;

    [Fact]
    public async Task ExtractionFailsWhenDirectoryCacheAdmissionIsRefused()
    {
        const int DirectoryCount = 10_000;
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, true))
            for (var i = 0; i < DirectoryCount; i++)
                archive.CreateEntry($"d{i:D5}/");
        var bytes = output.ToArray();

        // Give extraction only the peak allowance needed to read the archive itself.
        const long GenerousAllowanceBytes = 64 * 1024 * 1024;
        var measured = new MemoryGovernor(GenerousAllowanceBytes);
        var listingHost = new MockFileSystem { MemoryBudget = measured };
        listingHost.AddFile("/archive.zip", bytes);
        var listing = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", "-qql", "/archive.zip", "absent")));
        Assert.Equal(11, await listing.ExecuteAsync(listingHost, CancellationToken.None));

        var governor = new MemoryGovernor(measured.PeakBytes);
        var counted = new CountingMemoryBudget(governor);
        var host = new MockFileSystem { MemoryBudget = counted };
        host.AddFile("/archive.zip", bytes);
        var extraction = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", "/archive.zip")));

        Assert.Equal(1, await extraction.ExecuteAsync(host, CancellationToken.None));
        Assert.InRange((await host.ListDirectoryAsync(new FilePathLookup(ShellPath.Root, FileLinkFollowing.Follow), CancellationToken.None)).Entries.Count, 1, DirectoryCount);
        Assert.Contains("shared memory budget exhausted", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
        Assert.InRange(counted.AdmissionCalls, 1, 256);
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 0)]
    [InlineData(false, 1)]
    [InlineData(true, 1)]
    public async Task ArchiveInput_EnforcesByteBoundary(bool standardInput, int extraBytes)
    {
        var bytes = new byte[ArchiveLimit + extraBytes];
        // A valid empty directory with unused bytes before its end record.
        "PK\x05\x06"u8.CopyTo(bytes.AsSpan(bytes.Length - EndRecordBytes));
        const long MemoryBudgetBytes = 256 * 1024 + (ushort.MaxValue + 22) + 3L * 64 * 1024;
        var host = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(MemoryBudgetBytes) };
        if (standardInput)
            host.SetStandardInputBytes(bytes);
        else
            host.AddFile("/archive.zip", bytes);
        var requestedBytes = 0;
        host.BeforeReadBuffer = buffer =>
        {
            Assert.InRange(buffer, 1, 64 * 1024);
            requestedBytes += buffer;
        };
        var command = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation(
            "unzip", "-qql", standardInput ? "-" : "/archive.zip")));

        Assert.Equal(extraBytes == 0 ? 0 : 1, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        if (extraBytes == 0)
            Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        else
            Assert.Contains("shared memory budget exhausted", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
        Assert.InRange(requestedBytes, ArchiveLimit, ArchiveLimit + 64 * 1024);
        if (standardInput)
        {
            var read = await host.ReadBytesAsync(FileDescriptor.StdIn, new byte[1], CancellationToken.None);
            Assert.False(read.IsError);
        }
    }

    [Theory]
    [InlineData(10_000, false)]
    [InlineData(10_001, false)]
    [InlineData(10_001, true)]
    public async Task Directory_EnforcesEntryCountIncludingDuplicates(int count, bool understateCount)
    {
        var bytes = CreateArchive(count, 1, 0);
        if (understateCount)
        {
            var end = bytes.AsSpan(bytes.Length - EndRecordBytes);
            BinaryPrimitives.WriteUInt16LittleEndian(end[8..], 1);
            BinaryPrimitives.WriteUInt16LittleEndian(end[10..], 1);
        }
        var host = new MockFileSystem();
        host.AddFile("/archive.zip", bytes);
        var command = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation(
            "unzip", "-qql", "/archive.zip", "absent")));

        Assert.Equal(understateCount ? 1 : 11, await command.ExecuteAsync(host, CancellationToken.None));
        if (understateCount)
            Assert.Contains("invalid ZIP directory", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    public async Task Directory_EnforcesActualMetadataByteBoundary(int extraBytes, bool understateSize)
    {
        // 64 entries use exactly 16 MiB of admitted metadata, plus 8 MiB of input capacity.
        var bytes = CreateArchive(64, 65_362, extraBytes);
        if (understateSize)
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(bytes.Length - EndRecordBytes + 12), 0);
        const long MemoryBudgetBytes = 24L * 1024 * 1024 + (ushort.MaxValue + 22) + 256 * 1024;
        var host = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(MemoryBudgetBytes) };
        host.AddFile("/archive.zip", bytes);
        var command = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation(
            "unzip", "-qql", "/archive.zip", "absent")));

        Assert.Equal(extraBytes == 0 ? 11 : 1, await command.ExecuteAsync(host, CancellationToken.None));
        if (extraBytes != 0)
            Assert.Contains("shared memory budget exhausted", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-l")]
    [InlineData("-p")]
    [InlineData("-t")]
    public async Task ExcessiveDirectory_IsRejectedBeforeAnyOperation(string mode)
    {
        const long MemoryBudgetBytes = 2 * 1024 * 1024;
        var host = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(MemoryBudgetBytes) };
        host.AddFile("/archive.zip", CreateArchive(10_001, 1, 0));
        string[] arguments = mode.Length == 0 ? ["/archive.zip"] : [mode, "/archive.zip"];
        var errorDescriptor = new FileDescriptor(9);
        var command = Assert.IsType<Unzip>(Unzip.TryParse(new CommandInvocation(
            "unzip", arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], FileDescriptor.StdIn, FileDescriptor.StdOut, errorDescriptor)));

        Assert.Equal(1, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("shared memory budget exhausted", host.GetOutput(errorDescriptor));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.False(host.FileExists("/x"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(1UL, 0UL)]
    [InlineData(10_001UL, 0UL)]
    [InlineData(ulong.MaxValue, 0UL)]
    [InlineData(1UL, ulong.MaxValue)]
    public async Task Zip64_ValidatesWideCountsAndOffsets(ulong entries, ulong offsetAdjustment)
    {
        var original = CreateArchive(1, 1, 0);
        var endOffset = original.Length - EndRecordBytes;
        var directoryOffset = BinaryPrimitives.ReadUInt32LittleEndian(original.AsSpan(endOffset + 16));
        var bytes = new byte[original.Length + 56 + 20];
        original.AsSpan(0, endOffset).CopyTo(bytes);
        var record = bytes.AsSpan(endOffset, 56);
        "PK\x06\x06"u8.CopyTo(record);
        BinaryPrimitives.WriteUInt64LittleEndian(record[4..], 44);
        BinaryPrimitives.WriteUInt16LittleEndian(record[12..], 45);
        BinaryPrimitives.WriteUInt16LittleEndian(record[14..], 45);
        BinaryPrimitives.WriteUInt64LittleEndian(record[24..], entries);
        BinaryPrimitives.WriteUInt64LittleEndian(record[32..], entries);
        BinaryPrimitives.WriteUInt64LittleEndian(record[40..], (ulong)(endOffset - directoryOffset));
        BinaryPrimitives.WriteUInt64LittleEndian(record[48..], offsetAdjustment == 0 ? directoryOffset : offsetAdjustment);
        var locator = bytes.AsSpan(endOffset + 56, 20);
        "PK\x06\x07"u8.CopyTo(locator);
        BinaryPrimitives.WriteUInt64LittleEndian(locator[8..], (ulong)endOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(locator[16..], 1);
        var end = bytes.AsSpan(bytes.Length - EndRecordBytes);
        original.AsSpan(endOffset).CopyTo(end);
        BinaryPrimitives.WriteUInt16LittleEndian(end[8..], ushort.MaxValue);
        BinaryPrimitives.WriteUInt16LittleEndian(end[10..], ushort.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(end[16..], uint.MaxValue);
        var host = new MockFileSystem();
        host.AddFile("/archive.zip", bytes);
        var command = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", "-qql", "/archive.zip")));

        Assert.Equal(entries == 1 && offsetAdjustment == 0 ? 0 : 1,
            await command.ExecuteAsync(host, CancellationToken.None));
        if (entries == 1 && offsetAdjustment == 0)
            Assert.EndsWith("   x\n", host.GetOutput(FileDescriptor.StdOut));
        else
            Assert.StartsWith("unzip: ", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReadFailureOrCancellation_ClosesOwnedInput(bool cancel)
    {
        using var cancellation = new CancellationTokenSource();
        var host = new MockFileSystem();
        host.AddFile("/archive.zip", CreateArchive(1, 1, 0));
        host.BeforeDescriptorRead = _ =>
        {
            if (cancel)
                cancellation.Cancel();
            else
                throw new IOException("read failed");
        };
        var command = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", "-qql", "/archive.zip")));

        if (cancel)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => command.ExecuteAsync(host, cancellation.Token));
        else
            Assert.Equal(1, await command.ExecuteAsync(host, cancellation.Token));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task MaximumArchiveComment_IsAccepted()
    {
        using var bytes = new MemoryStream();
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Create, true))
        {
            archive.CreateEntry("x");
            archive.Comment = new string('c', ushort.MaxValue);
        }
        var host = new MockFileSystem();
        host.AddFile("/archive.zip", bytes.ToArray());
        var command = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", "-qql", "/archive.zip")));

        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.EndsWith("   x\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task TruncatedZip64Record_ReturnsDiagnostic()
    {
        // The locator fits, but no complete 56-byte ZIP64 end record can exist.
        var bytes = new byte[20 + EndRecordBytes];
        "PK\x06\x07"u8.CopyTo(bytes);
        var end = bytes.AsSpan(20);
        "PK\x05\x06"u8.CopyTo(end);
        BinaryPrimitives.WriteUInt16LittleEndian(end[8..], ushort.MaxValue);
        BinaryPrimitives.WriteUInt16LittleEndian(end[10..], ushort.MaxValue);
        var host = new MockFileSystem();
        host.AddFile("/archive.zip", bytes);
        var command = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", "-qql", "/archive.zip")));

        Assert.Equal(1, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.StartsWith("unzip: invalid ZIP directory", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    private static byte[] CreateArchive(int count, int nameLength, int lastNameExtraBytes)
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
        {
            var name = new string('x', nameLength);
            for (var i = 0; i < count; i++)
                zip.CreateEntry(i == count - 1 ? name + new string('y', lastNameExtraBytes) : name);
        }
        return output.ToArray();
    }
}
