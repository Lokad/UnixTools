using System.IO.Compression;
using System.IO.MemoryMappedFiles;
using System.Formats.Tar;
using System.Buffers.Binary;
using Lokad.ContentAddr;
using Lokad.ContentAddr.Mapped;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tree;

namespace Lokad.UnixTools.Tests;

public sealed class SeekableInspectionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PositionalReadsWaitForBorrowsAndPreserveSequentialLookahead(bool blobBacked)
    {
        var bytes = "abcdefghijkl"u8.ToArray();
        var blob = new StreamBlobRef(_ => Task.FromResult<Stream>(new MemoryStream(bytes, writable: false)),
            bytes.Length, default, _ => Task.FromResult<IReadOnlyList<Hash>>([]));
        var file = blobBacked ? TreeSource.BlobFile("input", bytes.Length, blob) : TreeSource.File("input", bytes);
        var governor = new MemoryGovernor(1024 * 1024);
        await using (var host = new BasicShellHost(TreeSource.Source(file), StandardShellTools.Registry,
            new MemoryStore(), ShellCaptureLimits.Standard, governor))
        {
            var opened = await host.OpenFileAsync(new FilePathLookup(new ShellPath("/input"), FileLinkFollowing.Follow), CancellationToken.None);
            var descriptor = Assert.IsType<FileDescriptor>(opened.FileDescriptor);
            using (var prefix = await host.ReadAsync(descriptor, new DescriptorReadRequest(4, 8), CancellationToken.None))
                prefix.Consume(2);

            DescriptorReadRequest continuation;
            Task<DescriptorReadAtResult> reading;
            var range = new byte[2];
            using (var lookahead = await host.ReadAsync(descriptor, new DescriptorReadRequest(4, 6), CancellationToken.None))
            {
                continuation = new DescriptorReadRequest(6, 6, lookahead.Position);
                reading = host.ReadAtAsync(descriptor, 10, range, CancellationToken.None).AsTask();
                Assert.False(reading.IsCompleted);
            }
            Assert.Equal(2, (await reading).Read?.BytesRead);
            Assert.Equal("kl"u8.ToArray(), range);
            Assert.Equal(6, continuation.MinimumBytes);
            using (var read = await host.ReadAsync(descriptor, continuation, CancellationToken.None))
            {
                Assert.Equal("cdefgh"u8.ToArray(), read.Content.ToArray());
                read.Consume(6);
            }
            using (var read = await host.ReadAsync(descriptor, new DescriptorReadRequest(4, 4), CancellationToken.None))
                Assert.Equal("ijkl"u8.ToArray(), read.Content.ToArray());
            Assert.Null(await host.CloseDescriptorAsync(descriptor));
        }
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Fact]
    public async Task UnsupportedPipeRangesPreserveBytesAndDifferFromClosedHandles()
    {
        var governor = new MemoryGovernor(1024 * 1024);
        await using (var host = new BasicShellHost(TreeSource.Empty(), StandardShellTools.Registry,
            new MemoryStore(), ShellCaptureLimits.Standard, governor))
        {
            var pipe = Assert.IsType<PipeDescriptors>((await host.CreatePipeAsync(CancellationToken.None, CancellationToken.None)).Descriptors);
            await host.WriteAsync(pipe.Write, "abc"u8.ToArray(), CancellationToken.None);
            var info = await host.GetReadInfoAsync(pipe.Read, CancellationToken.None);
            Assert.False(info.SupportsReadAt);
            Assert.Null(info.Length);
            Assert.Null(info.Error);
            var buffer = new byte[3];
            Assert.True((await host.ReadAtAsync(pipe.Read, 0, buffer, CancellationToken.None)).IsUnsupported);
            Assert.Equal(3, (await host.ReadBytesAsync(pipe.Read, buffer, CancellationToken.None)).BytesRead);
            Assert.Equal("abc"u8.ToArray(), buffer);
            Assert.Null(await host.CloseDescriptorAsync(pipe.Read));
            Assert.NotNull((await host.ReadAtAsync(pipe.Read, 0, buffer, CancellationToken.None)).Read?.Error);
            Assert.NotNull((await host.GetReadInfoAsync(pipe.Read, CancellationToken.None)).Error);
            Assert.Null(await host.CloseDescriptorAsync(pipe.Write));
        }
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Theory]
    [InlineData("cat /input", "abcdef")]
    [InlineData("tail -c 4 /input", "cdef")]
    [InlineData("tail -c 4 /empty", "")]
    [InlineData("zipinfo -1 /input.zip", "entry\n")]
    public async Task MappedBlobsSupportInspectionAndSequentialEof(string command, string expected)
    {
        using var output = new MemoryStream();
        using (var writer = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            writer.CreateEntry("entry");
        var zip = output.ToArray();
        var text = "abcdef"u8.ToArray();
        // TODO: Remove the spare byte once mapped reads at exact view EOF return zero.
        // Keep the explicitly sized view: default view sizing can hide this defect on Windows.
        var capacity = text.Length + zip.Length + 1;
        using var mapping = MemoryMappedFile.CreateNew(null, capacity);
        using var view = mapping.CreateViewAccessor(0, capacity);
        view.WriteArray(0, text, 0, text.Length);
        view.WriteArray(text.Length, zip, 0, zip.Length);
        var tree = TreeSource.Source(
            TreeSource.BlobFile("input", text.Length, new MemoryMappedBlobRef(0, default, view, 0, text.Length)),
            TreeSource.BlobFile("empty", 0, new MemoryMappedBlobRef(0, default, view, 0, 0)),
            TreeSource.BlobFile("input.zip", zip.Length, new MemoryMappedBlobRef(0, default, view, text.Length, zip.Length)));
        var governor = new MemoryGovernor(1024 * 1024);
        await using (var host = new BasicShellHost(tree, StandardShellTools.Registry, new MemoryStore(),
            ShellCaptureLimits.Standard, governor))
        {
            var result = await host.RunAsync(command, CancellationToken.None);
            Assert.Equal(0, result.ExitCode);
            Assert.Equal(expected, host.StandardOutput.TextContent);
            Assert.Empty(host.StandardError.TextContent);
        }
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Theory]
    [InlineData(3L * 1024 * 1024 * 1024)]
    [InlineData(5L * 1024 * 1024 * 1024)]
    public async Task PositionalReadsRejectTruncatedProviderPositions(long offset)
    {
        // ContentAddr's mapped reader currently truncates its cursor to Int32. Simulate that
        // fault so fixing the provider cannot break this guard test. A provider regression covers the
        // separate mapped EOF workaround above, not this large-offset truncation.
        const long Length = 6L * 1024 * 1024 * 1024;
        var source = new SparseStream([], [], Length) { TruncateSeekPosition = true };
        var blob = new StreamBlobRef(_ => Task.FromResult<Stream>(source), Length, default,
            _ => Task.FromResult<IReadOnlyList<Hash>>([]));
        var governor = new MemoryGovernor(1024 * 1024);
        await using (var host = new BasicShellHost(TreeSource.Source(TreeSource.BlobFile("input", Length, blob)),
            StandardShellTools.Registry, new MemoryStore(), ShellCaptureLimits.Standard, governor))
        {
            var opened = await host.OpenFileAsync(new FilePathLookup(new ShellPath("/input"), FileLinkFollowing.Follow), CancellationToken.None);
            var descriptor = Assert.IsType<FileDescriptor>(opened.FileDescriptor);
            var result = await host.ReadAtAsync(descriptor, offset, new byte[1], CancellationToken.None);
            Assert.Equal(0, result.Read?.BytesRead);
            Assert.Equal("inconsistent seek position\n", result.Read?.Error?.Message);
            Assert.Equal(0, source.BytesRead);
            Assert.Null(await host.CloseDescriptorAsync(descriptor));
        }
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Theory]
    [InlineData("-tf", true)]
    [InlineData("-xf", true)]
    [InlineData("-tf", false)]
    public async Task TarSkipsUnselectedPayloadThroughSeeking(string mode, bool seekable)
    {
        using var output = new MemoryStream();
        using (var writer = new TarWriter(output, leaveOpen: true))
        {
            await writer.WriteEntryAsync(new UstarTarEntry(TarEntryType.RegularFile, "large")
                { DataStream = new MemoryStream(new byte[8 * 1024 * 1024], writable: false) });
            await writer.WriteEntryAsync(new UstarTarEntry(TarEntryType.RegularFile, "picked")
                { DataStream = new MemoryStream("chosen"u8.ToArray(), writable: false) });
        }
        var bytes = output.ToArray();
        var source = new CountingReadStream(bytes) { Seekable = seekable };
        var blob = new StreamBlobRef(_ => Task.FromResult<Stream>(source), bytes.Length, default,
            _ => Task.FromResult<IReadOnlyList<Hash>>([]));
        var governor = new MemoryGovernor(1024 * 1024);
        await using (var host = new BasicShellHost(TreeSource.Source(TreeSource.BlobFile("input.tar", bytes.Length, blob)),
            StandardShellTools.Registry, new MemoryStore(), ShellCaptureLimits.Standard, governor))
        {
            var result = await host.RunAsync("tar " + mode + " /input.tar picked", CancellationToken.None);
            Assert.Equal(0, result.ExitCode);
            Assert.Empty(host.StandardError.TextContent);
            if (mode == "-tf")
                Assert.Equal("picked\n", host.StandardOutput.TextContent);
            else
                Assert.Equal("chosen", await host.ReadFileAsync(new FilePathLookup(new ShellPath("/picked"), FileLinkFollowing.Follow), CancellationToken.None));
            if (seekable)
                Assert.InRange(source.BytesRead, 1, 256 * 1024);
            else
                Assert.True(source.BytesRead >= 8 * 1024 * 1024);
            Assert.Equal(1, source.CloseCount);
        }
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Theory]
    [InlineData("zipinfo -1 /input.zip", "data.txt\n")]
    [InlineData("unzip -Z1 /input.zip *.txt", "data.txt\n")]
    [InlineData("unzip -p /input.zip data.txt | head -c 4", "data")]
    public async Task ZipInspectionReadsMetadataOrSelectedPrefixWithinSmallAllowance(string command, string expected)
    {
        var content = new byte[8 * 1024 * 1024];
        "data\n"u8.CopyTo(content);
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        using (var entry = zip.CreateEntry("data.txt", CompressionLevel.NoCompression).Open())
            entry.Write(content);
        var bytes = output.ToArray();
        var store = new MemoryStore();
        var written = await store.WriteAsync(bytes, CancellationToken.None);
        var source = new CountingReadStream(bytes);
        var blob = new ObservedBlob(store[written.Hash], delayOpen: false) { ContentStream = source };
        var governor = new MemoryGovernor(1024 * 1024);

        await using (var host = new BasicShellHost(TreeSource.Source(TreeSource.BlobFile("input.zip", bytes.Length, blob)),
            StandardShellTools.Registry, store, ShellCaptureLimits.Standard, governor))
        {
            var result = await host.RunAsync(command, CancellationToken.None);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal(expected, host.StandardOutput.TextContent);
            Assert.Empty(host.StandardError.TextContent);
            // The pipe may admit several producer batches before head closes its reader.
            Assert.InRange(source.BytesRead, 1, 512 * 1024);
            Assert.Equal(1, source.CloseCount);
        }
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Theory]
    [InlineData("-c 64")]
    [InlineData("-c +8388545")]
    public async Task ByteTailReadsOnlyTheRequestedRange(string options)
    {
        var bytes = new byte[8 * 1024 * 1024];
        bytes.AsSpan(bytes.Length - 64).Fill((byte)'x');
        var store = new MemoryStore();
        var written = await store.WriteAsync(bytes, CancellationToken.None);
        var source = new CountingReadStream(bytes);
        var blob = new ObservedBlob(store[written.Hash], delayOpen: false) { ContentStream = source };
        var governor = new MemoryGovernor(1024 * 1024);

        await using (var host = new BasicShellHost(TreeSource.Source(TreeSource.BlobFile("input", bytes.Length, blob)),
            StandardShellTools.Registry, store, ShellCaptureLimits.Standard, governor))
        {
            var result = await host.RunAsync("tail " + options + " /input", CancellationToken.None);

            Assert.Equal(0, result.ExitCode);
            Assert.Equal(new string('x', 64), host.StandardOutput.TextContent);
            Assert.Empty(host.StandardError.TextContent);
            Assert.Equal(64, source.BytesRead);
            Assert.Equal(1, source.CloseCount);
        }
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Fact]
    public async Task LargeDirectoryNeedsOnlyValidationAndArchiveReaderPasses()
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            for (var i = 0; i < 2_000; i++)
                zip.CreateEntry($"file{i:D5}");
        var bytes = output.ToArray();
        var store = new MemoryStore();
        var written = await store.WriteAsync(bytes, CancellationToken.None);
        var source = new CountingReadStream(bytes);
        var blob = new ObservedBlob(store[written.Hash], delayOpen: false) { ContentStream = source };
        var governor = new MemoryGovernor(4 * 1024 * 1024);
        var counted = new CountingMemoryBudget(governor);

        await using (var host = new BasicShellHost(TreeSource.Source(TreeSource.BlobFile("input.zip", bytes.Length, blob)),
            StandardShellTools.Registry, store, ShellCaptureLimits.Standard, counted))
        {
            var result = await host.RunAsync("unzip -qql /input.zip absent", CancellationToken.None);
            Assert.Equal(11, result.ExitCode);
            Assert.Empty(host.StandardOutput.TextContent);
            Assert.Empty(host.StandardError.TextContent);
            // The 110,000-byte directory exceeds the cache; two passes fit, three do not.
            Assert.InRange(source.BytesRead, 1, 256 * 1024);
            Assert.InRange(counted.AdmissionCalls, 1, 128);
            Assert.Equal(1, source.CloseCount);
        }
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Fact]
    public async Task DirectoryAdmissionRefusesBeforeScanningEveryEntry()
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            for (var i = 0; i < 20_000; i++)
                zip.CreateEntry($"file{i:D5}");
        var bytes = output.ToArray();
        var store = new MemoryStore();
        var written = await store.WriteAsync(bytes, CancellationToken.None);
        var source = new CountingReadStream(bytes);
        var blob = new ObservedBlob(store[written.Hash], delayOpen: false) { ContentStream = source };
        var governor = new MemoryGovernor(512 * 1024);
        var counted = new CountingMemoryBudget(governor);

        await using (var host = new BasicShellHost(TreeSource.Source(TreeSource.BlobFile("input.zip", bytes.Length, blob)),
            StandardShellTools.Registry, store, ShellCaptureLimits.Standard, counted))
        {
            var command = Assert.IsType<Zipinfo>(Zipinfo.TryParse(ZipTestHelpers.Invocation("zipinfo", "-1", "/input.zip")));
            Assert.Equal(1, await command.ExecuteAsync(host, CancellationToken.None));
            Assert.Contains("shared memory budget exhausted", host.StandardError.TextContent);
            Assert.Empty(host.StandardOutput.TextContent);
            Assert.InRange(source.BytesRead, 1, 128 * 1024);
            Assert.InRange(counted.AdmissionCalls, 1, 64);
            Assert.Equal(1, source.CloseCount);
        }
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Fact]
    public async Task PastEndRangesPreserveReadAhead()
    {
        var governor = new MemoryGovernor(1024 * 1024);
        var descriptor = new StreamFileDescriptor(new MemoryStream("abcdef"u8.ToArray()), governor);
        try
        {
            using (var prefix = await descriptor.ReadAsync(new DescriptorReadRequest(4, 6), CancellationToken.None))
                prefix.Consume(2);

            var result = await descriptor.ReadAtAsync(long.MaxValue, new byte[1], CancellationToken.None);
            Assert.Equal(ByteReadResult.EndOfFile, result.Read);
            using var next = await descriptor.ReadAsync(DescriptorReadRequest.UpTo(2), CancellationToken.None);
            Assert.Equal("cd"u8.ToArray(), next.Content.ToArray());
        }
        finally { await descriptor.CloseAsync(CancellationToken.None); }
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PositionalReadsHandleBoundariesWithoutConsumingInput(bool streamed)
    {
        var governor = new MemoryGovernor(1024 * 1024);
        IFileDescriptor descriptor = streamed
            ? new StreamFileDescriptor(new MemoryStream("abcdefgh"u8.ToArray()), governor)
            : new InMemoryDescriptor("abcdefgh"u8.ToArray(), includeSourceOnWrite: false, governor);
        var info = await descriptor.GetReadInfoAsync(CancellationToken.None);
        Assert.True(info.SupportsReadAt);
        Assert.Equal(8, info.Length);
        var bytes = new byte[4];
        var last = await descriptor.ReadAtAsync(6, bytes, CancellationToken.None);
        Assert.Equal(ByteReadResult.Success(2, reachedEoF: true), last.Read);
        Assert.Equal("gh"u8.ToArray(), bytes[..2]);
        Assert.Equal(ByteReadResult.EndOfFile, (await descriptor.ReadAtAsync(8, bytes, CancellationToken.None)).Read);
        await Assert.ThrowsAsync<ArgumentException>(() => descriptor.ReadAtAsync(0, Memory<byte>.Empty, CancellationToken.None).AsTask());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => descriptor.ReadAtAsync(-1, bytes, CancellationToken.None).AsTask());
        using (var beginning = await descriptor.ReadAsync(DescriptorReadRequest.UpTo(2), CancellationToken.None))
            Assert.Equal("ab"u8.ToArray(), beginning.Content.ToArray());
        await descriptor.CloseAsync(CancellationToken.None);
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Fact]
    public async Task SnapshotRangesKeepTheCapturedVersionAndIndependentCursors()
    {
        var governor = new MemoryGovernor(1024 * 1024);
        await using (var host = new BasicShellHost(TreeSource.Source(TreeSource.File("input", "original")),
            StandardShellTools.Registry, new MemoryStore(), ShellCaptureLimits.Standard, governor))
        {
            var path = new FilePathLookup(new ShellPath("/input"), FileLinkFollowing.Follow);
            var snapshot = (await host.ResolveFileAsync(path, CancellationToken.None)).File?.Snapshot;
            Assert.NotNull(snapshot);
            Assert.True(await host.WriteFileAsync(path, "replaced", CancellationToken.None));
            var first = (await host.OpenReadAsync(snapshot, FileReadOpenMode.Immediate, CancellationToken.None)).FileDescriptor;
            var second = (await host.OpenReadAsync(snapshot, FileReadOpenMode.Immediate, CancellationToken.None)).FileDescriptor;
            Assert.NotNull(first);
            Assert.NotNull(second);

            using (var source = new HostDescriptorReadStream(host, first.Value, CancellationToken.None))
            {
                await source.EnableRandomAccessAsync(governor, CancellationToken.None);
                source.Position = 4;
                var bytes = new byte[4];
                Assert.Equal(4, await source.ReadAsync(bytes, CancellationToken.None));
                Assert.Equal("inal"u8.ToArray(), bytes);
            }
            using (var source = new HostDescriptorReadStream(host, second.Value, CancellationToken.None))
            {
                var bytes = new byte[4];
                Assert.Equal(4, await source.ReadAsync(bytes, CancellationToken.None));
                Assert.Equal("orig"u8.ToArray(), bytes);
            }
            await host.CloseDescriptorAsync(first.Value);
            await host.CloseDescriptorAsync(second.Value);
        }
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Fact]
    public async Task CancellationDuringSeekableArchiveReadReleasesInputAndCache()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new MemoryStore();
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            zip.CreateEntry("empty");
        var bytes = output.ToArray();
        var written = await store.WriteAsync(bytes, CancellationToken.None);
        var source = new CountingReadStream(bytes) { BeforeRead = cancellation.Cancel };
        var blob = new ObservedBlob(store[written.Hash], delayOpen: false) { ContentStream = source };
        var governor = new MemoryGovernor(1024 * 1024);
        await using (var host = new BasicShellHost(TreeSource.Source(TreeSource.BlobFile("input.zip", bytes.Length, blob)),
            StandardShellTools.Registry, store, ShellCaptureLimits.Standard, governor))
        {
            var tool = Assert.IsType<Zipinfo>(Zipinfo.TryParse(ZipTestHelpers.Invocation("zipinfo", "/input.zip")));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, cancellation.Token));
            Assert.Equal(1, source.CloseCount);
        }
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Fact]
    public async Task Zip64DirectoryBeyondFourGiBRequiresNoArchiveSizedAllocation()
    {
        using var output = new MemoryStream();
        using (var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            zip.CreateEntry("empty");
        var small = output.ToArray();
        var directoryOffset = (int)BinaryPrimitives.ReadUInt32LittleEndian(small.AsSpan(small.Length - 6));
        var directory = small[directoryOffset..^22];
        const long WideOffset = 5L * 1024 * 1024 * 1024;
        var suffix = new byte[directory.Length + 56 + 20 + 22];
        directory.CopyTo(suffix, 0);
        var record = suffix.AsSpan(directory.Length, 56);
        "PK\x06\x06"u8.CopyTo(record);
        BinaryPrimitives.WriteUInt64LittleEndian(record[4..], 44);
        BinaryPrimitives.WriteUInt16LittleEndian(record[12..], 45);
        BinaryPrimitives.WriteUInt16LittleEndian(record[14..], 45);
        BinaryPrimitives.WriteUInt64LittleEndian(record[24..], 1);
        BinaryPrimitives.WriteUInt64LittleEndian(record[32..], 1);
        BinaryPrimitives.WriteUInt64LittleEndian(record[40..], (ulong)directory.Length);
        BinaryPrimitives.WriteUInt64LittleEndian(record[48..], WideOffset);
        var locator = suffix.AsSpan(directory.Length + 56, 20);
        "PK\x06\x07"u8.CopyTo(locator);
        BinaryPrimitives.WriteUInt64LittleEndian(locator[8..], (ulong)(WideOffset + directory.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(locator[16..], 1);
        small.AsSpan(small.Length - 22).CopyTo(suffix.AsSpan(suffix.Length - 22));
        BinaryPrimitives.WriteUInt16LittleEndian(suffix.AsSpan(suffix.Length - 14), ushort.MaxValue);
        BinaryPrimitives.WriteUInt16LittleEndian(suffix.AsSpan(suffix.Length - 12), ushort.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(suffix.AsSpan(suffix.Length - 6), uint.MaxValue);
        var source = new SparseStream(small[..directoryOffset], suffix, WideOffset);
        var store = new MemoryStore();
        var written = await store.WriteAsync(small, CancellationToken.None);
        var blob = new ObservedBlob(store[written.Hash], delayOpen: false) { ContentStream = source };
        var governor = new MemoryGovernor(1024 * 1024);

        await using (var host = new BasicShellHost(TreeSource.Source(TreeSource.BlobFile("large.zip", source.Length, blob)),
            StandardShellTools.Registry, store, ShellCaptureLimits.Standard, governor))
        {
            var result = await host.RunAsync("zipinfo -1 /large.zip", CancellationToken.None);
            Assert.Equal(0, result.ExitCode);
            Assert.Equal("empty\n", host.StandardOutput.TextContent);
            Assert.Empty(host.StandardError.TextContent);
            Assert.InRange(source.BytesRead, 1, 256 * 1024);
        }
        Assert.Equal(0, governor.ReservedBytes);
    }

    private sealed class SparseStream(byte[] prefix, byte[] suffix, long suffixOffset) : Stream
    {
        private long _position;
        public bool TruncateSeekPosition { get; init; }
        public long BytesRead { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => suffixOffset + suffix.Length;
        public override long Position { get => _position; set => Seek(value, SeekOrigin.Begin); }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var count = (int)Math.Min(buffer.Length, Math.Max(0, Length - _position));
            buffer.Span[..count].Clear();
            Copy(prefix, 0);
            Copy(suffix, suffixOffset);
            _position += count;
            BytesRead += count;
            return ValueTask.FromResult(count);

            void Copy(byte[] segment, long offset)
            {
                var start = Math.Max(_position, offset);
                var end = Math.Min(_position + count, offset + segment.Length);
                if (end > start)
                    segment.AsSpan((int)(start - offset), (int)(end - start))
                        .CopyTo(buffer.Span[(int)(start - _position)..]);
            }
        }
        public override long Seek(long offset, SeekOrigin origin)
        {
            var position = checked(origin switch
            {
                SeekOrigin.Begin => offset,
                SeekOrigin.Current => _position + offset,
                SeekOrigin.End => Length + offset,
                _ => throw new ArgumentOutOfRangeException(nameof(origin))
            });
            _position = TruncateSeekPosition ? unchecked((int)position) : position;
            return position;
        }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
