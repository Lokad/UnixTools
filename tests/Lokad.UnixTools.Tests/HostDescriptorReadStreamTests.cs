using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Lokad.ContentAddr.Memory;
using Lokad.ContentAddr;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tree;
using Xunit;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class HostDescriptorReadStreamTests
{
    [Theory]
    [InlineData(0, 65_536)]
    [InlineData(1, 500_000)]
    public async Task CancelledRefillCanRetryAtTheRequestedOffset(int consumedBeforeCancellation, long retryOffset)
    {
        var bytes = Enumerable.Range(0, 1_000_000).Select(i => (byte)(17 * i + i / 8192)).ToArray();
        var source = new ControlledStream(bytes);
        var governor = new MemoryGovernor(TestMemoryBudget.DefaultBytes);
        await using (var host = CreateControlledHost(source, governor))
        {
            var opened = await host.OpenFileAsync(new FilePathLookup(new ShellPath("/input"), FileLinkFollowing.Follow), CancellationToken.None);
            var descriptor = Assert.IsType<FileDescriptor>(opened.FileDescriptor);
            using var stream = new HostDescriptorReadStream(host, descriptor, CancellationToken.None);
            await stream.EnableRandomAccessAsync(governor, CancellationToken.None);
            var buffer = new byte[1];
            Assert.Equal(1, await stream.ReadAsync(buffer, CancellationToken.None));
            source.CancelReadAfterBytes = consumedBeforeCancellation;
            stream.Position = 500_000;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => stream.ReadAsync(buffer, CancellationToken.None).AsTask());

            stream.Position = retryOffset;
            Assert.Equal(1, await stream.ReadAsync(buffer, CancellationToken.None));
            Assert.Equal(bytes[retryOffset], buffer[0]);
            Assert.Null(await host.CloseDescriptorAsync(descriptor));
        }
        Assert.Equal(1, source.Closes);
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Fact]
    public async Task CapabilityInspectionDoesNotSeekOrConsumeLookahead()
    {
        var source = new ControlledStream("abcdefghijklmnopqrst"u8.ToArray());
        var governor = new MemoryGovernor(TestMemoryBudget.DefaultBytes);
        await using (var host = CreateControlledHost(source, governor))
        {
            var opened = await host.OpenFileAsync(new FilePathLookup(new ShellPath("/input"), FileLinkFollowing.Follow), CancellationToken.None);
            var descriptor = Assert.IsType<FileDescriptor>(opened.FileDescriptor);
            using (var prefix = await host.ReadAsync(descriptor, new DescriptorReadRequest(10, 10), CancellationToken.None))
                prefix.Consume(8);
            source.FailureAfterSeek = new IOException("inspection must not seek");
            using var stream = new HostDescriptorReadStream(host, descriptor, CancellationToken.None);
            await stream.EnableRandomAccessAsync(governor, CancellationToken.None);
            Assert.Equal(20, stream.Length);
            Assert.Equal(10, source.Position);
            Assert.Equal(0, source.Seeks);
            using (var read = await host.ReadAsync(descriptor, DescriptorReadRequest.UpTo(2), CancellationToken.None))
                Assert.Equal("ij"u8.ToArray(), read.Content.ToArray());
            Assert.Null(await host.CloseDescriptorAsync(descriptor));
        }
        Assert.Equal(1, source.Closes);
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedPositionalIoPreservesSequentialLookaheadAndRefill(bool cancelRead)
    {
        var source = new ControlledStream("abcdefghijklmnopqrst"u8.ToArray());
        var governor = new MemoryGovernor(TestMemoryBudget.DefaultBytes);
        await using (var host = CreateControlledHost(source, governor))
        {
            var opened = await host.OpenFileAsync(new FilePathLookup(new ShellPath("/input"), FileLinkFollowing.Follow), CancellationToken.None);
            var descriptor = Assert.IsType<FileDescriptor>(opened.FileDescriptor);
            using (var prefix = await host.ReadAsync(descriptor, new DescriptorReadRequest(10, 10), CancellationToken.None))
                prefix.Consume(8);
            if (cancelRead)
            {
                source.CancelReadAfterBytes = 1;
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => host.ReadAtAsync(descriptor, 15, new byte[2], CancellationToken.None).AsTask());
            }
            else
            {
                source.FailureAfterSeek = new IOException("range seek failed");
                Assert.NotNull((await host.ReadAtAsync(descriptor, 15, new byte[2], CancellationToken.None)).Read?.Error);
            }
            using (var read = await host.ReadAsync(descriptor, new DescriptorReadRequest(6, 6), CancellationToken.None))
                Assert.Equal("ijklmn"u8.ToArray(), read.Content.ToArray());
            Assert.Null(await host.CloseDescriptorAsync(descriptor));
        }
        Assert.Equal(1, source.Closes);
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Fact]
    public async Task AdaptersOverOneDescriptorHaveIndependentPositions()
    {
        var bytes = new byte[1_000_000];
        "first"u8.CopyTo(bytes.AsSpan(400_000));
        "second"u8.CopyTo(bytes.AsSpan(800_000));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var source = new ControlledStream(bytes) { ReadStarted = started, ReadDelay = release.Task };
        var governor = new MemoryGovernor(TestMemoryBudget.DefaultBytes);
        await using (var host = CreateControlledHost(source, governor))
        {
            var opened = await host.OpenFileAsync(new FilePathLookup(new ShellPath("/input"), FileLinkFollowing.Follow), CancellationToken.None);
            var descriptor = Assert.IsType<FileDescriptor>(opened.FileDescriptor);
            using var first = new HostDescriptorReadStream(host, descriptor, CancellationToken.None);
            using var second = new HostDescriptorReadStream(host, descriptor, CancellationToken.None);
            await first.EnableRandomAccessAsync(governor, CancellationToken.None);
            await second.EnableRandomAccessAsync(governor, CancellationToken.None);
            first.Position = 400_000;
            second.Position = 800_000;
            var firstBytes = new byte[5];
            var secondBytes = new byte[6];
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var firstRead = first.ReadAsync(firstBytes, cancellation.Token).AsTask();
            Task<int>? secondRead = null;
            bool secondWaited;
            try
            {
                await started.Task.WaitAsync(cancellation.Token);
                secondRead = second.ReadAsync(secondBytes, cancellation.Token).AsTask();
                secondWaited = !secondRead.IsCompleted;
            }
            finally
            {
                release.TrySetResult();
                await Task.WhenAll(firstRead, secondRead ?? Task.CompletedTask).WaitAsync(TimeSpan.FromSeconds(10));
            }
            Assert.True(secondWaited);
            Assert.Equal("first"u8.ToArray(), firstBytes);
            Assert.Equal("second"u8.ToArray(), secondBytes);
            Assert.Equal(400_005, first.Position);
            Assert.Equal(800_006, second.Position);
            Assert.Null(await host.CloseDescriptorAsync(descriptor));
        }
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Fact]
    public async Task LocalSeeksValidateBoundsAndReadThroughEof()
    {
        var source = new ControlledStream("abcdef"u8.ToArray());
        var governor = new MemoryGovernor(TestMemoryBudget.DefaultBytes);
        await using (var host = CreateControlledHost(source, governor))
        {
            var opened = await host.OpenFileAsync(new FilePathLookup(new ShellPath("/input"), FileLinkFollowing.Follow), CancellationToken.None);
            var descriptor = Assert.IsType<FileDescriptor>(opened.FileDescriptor);
            using var stream = new HostDescriptorReadStream(host, descriptor, CancellationToken.None);
            await stream.EnableRandomAccessAsync(governor, CancellationToken.None);
            stream.Position = 2;
            Assert.Throws<IOException>(() => stream.Seek(long.MaxValue, SeekOrigin.Current));
            Assert.Throws<IOException>(() => stream.Seek(-1, SeekOrigin.Begin));
            Assert.Throws<ArgumentOutOfRangeException>(() => stream.Seek(0, (SeekOrigin)123));
            Assert.Equal(2, stream.Position);
            Assert.Equal(5, stream.Seek(-1, SeekOrigin.End));
            Assert.Equal(0, source.Seeks);
            var bytes = new byte[2];
            Assert.Equal(1, await stream.ReadAsync(bytes, CancellationToken.None));
            Assert.Equal((byte)'f', bytes[0]);
            Assert.Equal(0, await stream.ReadAsync(bytes, CancellationToken.None));
            Assert.Null(await host.CloseDescriptorAsync(descriptor));
        }
        Assert.Equal(0, governor.ReservedBytes);
    }

    private static BasicShellHost CreateControlledHost(ControlledStream source, IMemoryBudget memory)
    {
        var blob = new StreamBlobRef(_ => Task.FromResult<Stream>(source), source.Length, default,
            _ => Task.FromResult<IReadOnlyList<Hash>>([]));
        return new BasicShellHost(TreeSource.Source(TreeSource.BlobFile("input", source.Length, blob)),
            StandardShellTools.Registry, new MemoryStore(), ShellCaptureLimits.Standard, memory);
    }

    private sealed class ControlledStream(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        public int? CancelReadAfterBytes { get; set; }
        public TaskCompletionSource? ReadStarted { get; init; }
        public Task? ReadDelay { get; set; }
        public Exception? FailureAfterSeek { get; set; }
        public int Seeks { get; private set; }
        public int Closes { get; private set; }

        public override long Seek(long offset, SeekOrigin origin)
        {
            Seeks++;
            var position = base.Seek(offset, origin);
            if (FailureAfterSeek is { } failure)
            {
                FailureAfterSeek = null;
                throw failure;
            }
            return position;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            if (ReadDelay is { } delay)
            {
                ReadDelay = null;
                ReadStarted?.SetResult();
                await delay.WaitAsync(cancellationToken);
            }
            if (CancelReadAfterBytes is { } count)
            {
                CancelReadAfterBytes = null;
                if (count != 0)
                    await base.ReadAsync(buffer[..count], cancellationToken);
                throw new OperationCanceledException();
            }
            return await base.ReadAsync(buffer, cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Closes++;
            base.Dispose(disposing);
        }
    }

    [Fact]
    public async Task UsesBoundedRawReads()
    {
        var host = new TestOperationVisitor([]);
        host.EnqueueByteReadResult(
            "newline-free"u8.ToArray(),
            ByteReadResult.Success("newline-free"u8.Length, reachedEoF: false));
        var stream = new HostDescriptorReadStream(host, FileDescriptor.StdIn, CancellationToken.None);
        var buffer = new byte[32];

        var bytesRead = await stream.ReadAsync(buffer, CancellationToken.None);

        Assert.Equal("newline-free"u8.Length, bytesRead);
        Assert.True(buffer.AsSpan(0, bytesRead).SequenceEqual("newline-free"u8));
    }

    [Fact]
    public async Task RemembersEofReportedWithFinalBytes()
    {
        var host = new TestOperationVisitor([]);
        host.EnqueueByteReadResult(
            "final"u8.ToArray(),
            ByteReadResult.Success("final"u8.Length, reachedEoF: true));
        var stream = new HostDescriptorReadStream(host, FileDescriptor.StdIn, CancellationToken.None);
        var buffer = new byte[16];

        Assert.Equal("final"u8.Length, await stream.ReadAsync(buffer, CancellationToken.None));
        Assert.Equal(0, await stream.ReadAsync(buffer, CancellationToken.None));
    }

    [Fact]
    public void LatchesFailureThatAlsoReachesEndOfFile()
    {
        var host = new TestOperationVisitor([]);
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.ReadFailure);
        var stream = new HostDescriptorReadStream(host, FileDescriptor.StdIn, CancellationToken.None);

        var first = Assert.Throws<ShellDescriptorReadException>(() => stream.ReadByte());
        var second = Assert.Throws<ShellDescriptorReadException>(() => stream.ReadByte());

        Assert.Equal(first.Message, second.Message);
        Assert.Equal(OperationError.BadFileDescriptor, first.Error);
        Assert.Equal(first.Error, second.Error);
    }

    [Fact]
    public async Task DrainsCachedFailureBytesBeforeThrowing()
    {
        var governor = new MemoryGovernor(TestMemoryBudget.DefaultBytes);
        await using var files = new BasicShellHost(TreeSource.Source(TreeSource.File("input", "abcdef")),
            StandardShellTools.Registry, new MemoryStore(), ShellCaptureLimits.Standard, governor);
        var opened = await files.OpenFileAsync(new FilePathLookup(new ShellPath("/input"), FileLinkFollowing.Follow), CancellationToken.None);
        var descriptor = Assert.IsType<FileDescriptor>(opened.FileDescriptor);
        var host = new TestOperationVisitor([]) { FileHost = files, MemoryBudget = files.MemoryBudget };
        var cause = new OperationError("read error\n");
        host.EnqueueByteReadResult(
            "abcdef"u8.ToArray(), ByteReadResult.Failure(6, cause, reachedEoF: false));
        var baseline = governor.ReservedBytes;
        using (var stream = new HostDescriptorReadStream(host, descriptor, CancellationToken.None))
        {
            await stream.EnableRandomAccessAsync(host.MemoryBudget, CancellationToken.None);
            var buffer = new byte[2];
            foreach (var expected in new[] { "ab", "cd", "ef" })
            {
                Assert.Equal(2, await stream.ReadAsync(buffer, CancellationToken.None));
                Assert.Equal(expected, System.Text.Encoding.UTF8.GetString(buffer));
            }
            var exception = Assert.Throws<ShellDescriptorReadException>(() => stream.ReadByte());
            Assert.Equal(cause, exception.Error);
        }
        Assert.Equal(baseline, governor.ReservedBytes);
        await files.CloseDescriptorAsync(descriptor);
    }

    [Fact]
    public Task CombinesDistinctCancellationTokens_WhenLifetimeIsCanceled() =>
        AssertDistinctCancellationAsync(CancellationSource.Lifetime);

    [Fact]
    public Task CombinesDistinctCancellationTokens_WhenReadIsCanceled() =>
        AssertDistinctCancellationAsync(CancellationSource.Read);

    private static async Task AssertDistinctCancellationAsync(CancellationSource cancellationSource)
    {
        using var lifetimeCancellation = new CancellationTokenSource();
        using var readCancellation = new CancellationTokenSource();
        var host = new BasicShellHost(TreeSource.Empty(), StandardShellTools.Registry, store: new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        var pipe = Assert.IsType<PipeDescriptors>((await host.CreatePipeAsync(lifetimeToken: CancellationToken.None, CancellationToken.None)).Descriptors);
        var stream = new HostDescriptorReadStream(host, pipe.Read, lifetimeCancellation.Token);

        try
        {
            var readTask = stream.ReadAsync(new byte[1], readCancellation.Token).AsTask();
            Assert.False(readTask.IsCompleted);

            var cancellationToTrigger = cancellationSource == CancellationSource.Lifetime
                ? lifetimeCancellation
                : readCancellation;
            var cancellationToRemainActive = cancellationSource == CancellationSource.Lifetime
                ? readCancellation
                : lifetimeCancellation;
            cancellationToTrigger.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => readTask);
            Assert.False(cancellationToRemainActive.IsCancellationRequested);
        }
        finally
        {
            await host.CloseDescriptorAsync(pipe.Write);
            await host.CloseDescriptorAsync(pipe.Read);
        }
    }

    private enum CancellationSource
    {
        Lifetime,
        Read
    }
}
