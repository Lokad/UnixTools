using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class JoinMemoryTests
{
    [Theory]
    [InlineData("0")]
    [InlineData("2.1")]
    public async Task Join_BoundsRecordMetadata(string projection)
    {
        var host = new MockFileSystem();
        host.AddFile("/left", "k first\nk second\n");
        var right = new byte[3 * 1024 * 1024];
        for (var index = 0; index < right.Length; index += 2)
        {
            right[index] = (byte)'k';
            right[index + 1] = (byte)'\n';
        }
        host.AddFile("/right", right);
        var errorDescriptor = new FileDescriptor(42);
        var tool = Assert.IsType<Join>(Join.TryParse(new CommandInvocation(
            "join", [ShellValue.FromText("-o"), ShellValue.FromText(projection), ShellValue.FromText("/left"), ShellValue.FromText("/right")], currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdErr: errorDescriptor, stdIn: null)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("Shared memory budget exhausted.", host.GetOutput(errorDescriptor));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.True(host.AppendCallCount > 1);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Join_BoundsRetainedRecordBytes()
    {
        var host = new MockFileSystem();
        host.AddFile("/left", "k first\nk second\n");
        var chunk = CreateLongRecordChunk();
        SetGeneratedStandardInput(host, chunk, 2048);
        var tool = Assert.IsType<Join>(Join.TryParse(new CommandInvocation(
            "join", [ShellValue.FromText("-o"), ShellValue.FromText("0"), ShellValue.FromText("/left"), ShellValue.FromText("-")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("Shared memory budget exhausted.", host.GetOutput(FileDescriptor.StdErr));
        Assert.StartsWith("k\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.InRange(host.ReadCallCount, 2, 2048);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Join_ReleasesTheAllowanceBetweenGroups()
    {
        const int groupSize = 300_000;
        var host = new MockFileSystem();
        host.AddFile("/left", "k first\nk second\nm third\nm fourth\n");
        var right = new byte[4 * groupSize];
        for (var index = 0; index < right.Length; index += 2)
        {
            right[index] = index < 2 * groupSize ? (byte)'k' : (byte)'m';
            right[index + 1] = (byte)'\n';
        }
        host.AddFile("/right", right);
        var tool = Assert.IsType<Join>(Join.TryParse(new CommandInvocation(
            "join", [ShellValue.FromText("-o"), ShellValue.FromText("0"), ShellValue.FromText("/left"), ShellValue.FromText("/right")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        var output = host.GetOutputBytes(FileDescriptor.StdOut);
        Assert.Equal(8 * groupSize, output.Length);
        Assert.Equal(2 * groupSize, output.AsSpan(0, 4 * groupSize).Count((byte)'k'));
        Assert.Equal(2 * groupSize, output.AsSpan(4 * groupSize).Count((byte)'m'));
        Assert.Equal(4 * groupSize, output.AsSpan().Count((byte)'\n'));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Join_DoesNotChargeDiscardedRows(bool streamLeft)
    {
        var host = new MockFileSystem();
        host.AddFile("/fixed", "k\n");
        SetGeneratedStandardInput(host, CreateLongRecordChunk(), 5120);
        var paths = streamLeft ? new[] { "-", "/fixed" } : new[] { "/fixed", "-" };
        var tool = Assert.IsType<Join>(Join.TryParse(new CommandInvocation(
            "join", [ShellValue.FromText("-o"), ShellValue.FromText("0"), .. paths.Select(ShellValue.FromText)], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(string.Concat(Enumerable.Repeat("k\n", 5120)), host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Join_ReportsOversizedRecordsAndClosesInputs()
    {
        var host = new MockFileSystem();
        host.AddFile("/left", "k first\nk second\n");
        var chunk = CreateLongRecordChunk();
        chunk[65535] = (byte)'x';
        SetGeneratedStandardInput(host, chunk, 1025);
        var tool = Assert.IsType<Join>(Join.TryParse(new CommandInvocation(
            "join", [ShellValue.FromText("/left"), ShellValue.FromText("-")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("Shared memory budget exhausted.", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Join_ChargesSplitRecordGrowthBeforeTheRecordLimit()
    {
        var host = new TestOperationVisitor([]);
        host.EnqueueOpenFileDescriptor(4);
        host.EnqueueOpenFileDescriptor(5);
        host.EnqueueByteReadResult("k\nk\n"u8.ToArray(), ByteReadResult.Success(4, reachedEoF: true));
        host.EnqueueByteReadResult("k\nk "u8.ToArray(), ByteReadResult.Success(4, reachedEoF: false));
        var chunk = new byte[64 * 1024];
        chunk.AsSpan().Fill((byte)'x');
        // 26 MiB is below the record limit but its buffer growth exhausts the
        // group allowance. An additional read would fail this host's queue.
        host.EnqueueByteReadResult(chunk.AsMemory(0, chunk.Length - 4),
            ByteReadResult.Success(chunk.Length - 4, reachedEoF: false));
        for (var index = 1; index < 26 * 16; index++)
            host.EnqueueByteReadResult(chunk, ByteReadResult.Success(chunk.Length, reachedEoF: false));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueCloseDescriptorException(new IOException("cleanup failed"));
        host.EnqueueCloseDescriptorException(new IOException("cleanup failed"));
        var tool = Assert.IsType<Join>(Join.TryParse(new CommandInvocation(
            "join", [ShellValue.FromText("-o"), ShellValue.FromText("0"), ShellValue.FromText("/left"), ShellValue.FromText("/right")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal([new FileDescriptor(4), new FileDescriptor(5)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Join_StopsBufferingWhenOutputCloses(bool appendFailed)
    {
        var host = new MockFileSystem
        {
            AppendRemainsOpen = false,
            AppendError = !appendFailed ? null : new OperationError("Write failed\n")
        };
        host.AddFile("/left", "k first\nk second\n");
        SetGeneratedStandardInput(host, CreateLongRecordChunk(), 4096);
        var tool = Assert.IsType<Join>(Join.TryParse(new CommandInvocation(
            "join", [ShellValue.FromText("/left"), ShellValue.FromText("-")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(appendFailed ? 1 : 0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.InRange(host.ReadCallCount, 2, 3);
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Join_CancellationClosesBothInputs()
    {
        using var cancellation = new CancellationTokenSource();
        var host = new MockFileSystem();
        host.AddFile("/left", "k first\nk second\n");
        host.AddFile("/right", string.Concat(Enumerable.Repeat("k value\n", 10_000)));
        host.BeforeRead = () =>
        {
            if (host.ReadCallCount == 3)
                cancellation.Cancel();
        };
        var tool = Assert.IsType<Join>(Join.TryParse(new CommandInvocation(
            "join", [ShellValue.FromText("/left"), ShellValue.FromText("/right")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, cancellation.Token));
        Assert.Equal(0, host.OpenFileCount);
    }

    private static byte[] CreateLongRecordChunk()
    {
        // One unread byte keeps the generated stream open until its next read.
        var chunk = new byte[64 * 1024 + 1];
        chunk.AsSpan().Fill((byte)'x');
        chunk[0] = (byte)'k';
        chunk[1] = (byte)' ';
        chunk[65535] = (byte)'\n';
        return chunk;
    }

    private static void SetGeneratedStandardInput(MockFileSystem host, byte[] chunk, int chunkCount)
    {
        var descriptor = FileDescriptor.StdIn;
        var readCount = 0;
        host.BeforeDescriptorRead = current => descriptor = current;
        host.BeforeReadBuffer = buffer =>
        {
            if (descriptor != FileDescriptor.StdIn)
                return;
            Assert.InRange(buffer, 1, 64 * 1024);
            host.SetStandardInputBytes(readCount++ < chunkCount ? chunk : []);
        };
    }
}
