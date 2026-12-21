using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed class FifoInputTests
{
    private static readonly FileDescriptor Stream = new(7);
    private static readonly FilePathResolutionResult Fifo = FilePathResolutionResult.Success(
        FilePathInfo.FromKind(FilePathKind.Fifo)) with { File = FileSnapshotResult.NotFile(FilePathKind.Fifo) };

    [Fact]
    public async Task CmpStopsAtItsLimitWithoutWaitingForEofOnEitherStream()
    {
        var host = new TestOperationVisitor([])
        {
            PathResolutions = [Fifo],
            OpenFifoOverride = (_, _) => Task.FromResult(FileOpenResult.Opened(Stream, readSize: null))
        };
        var firstByte = ByteReadResult.Success(1, reachedEoF: false);
        host.EnqueueByteReadResult("a"u8.ToArray(), firstByte);
        host.EnqueueByteReadResult("a"u8.ToArray(), firstByte);
        host.EnqueueCloseDescriptor();
        Assert.Equal(0, await RunAsync(host, "cmp -n1 /stream -", CancellationToken.None));
        Assert.Equal(Stream, Assert.Single(host.ClosedDescriptors));
    }

    [Theory]
    [InlineData("cat", "hit\nmiss\n")]
    [InlineData("grep -F hit", "hit\n")]
    [InlineData("rg -F --no-filename hit", "hit\n")]
    [InlineData("head -n 1", "hit\n")]
    [InlineData("head -n -1", "hit\n")]
    [InlineData("head -c -5", "hit\n")]
    [InlineData("tail -c5", "miss\n")]
    [InlineData("tail -n1", "miss\n")]
    [InlineData("wc -l", "2 alias/../stream\n")]
    public async Task OpensExplicitInputOnceInTraversalOrder(string command, string expected)
    {
        var opens = new List<FilePathLookup>();
        var host = new TestOperationVisitor([])
        {
            PathResolutions = [Fifo],
            RecordAppends = true,
            OpenFifoOverride = (path, _) =>
            {
                opens.Add(path);
                return Task.FromResult(FileOpenResult.Opened(Stream, readSize: null));
            },
            BeforeDescriptorRead = descriptor => Assert.Equal(Stream, descriptor)
        };
        var bytes = "hit\nmiss\n"u8.ToArray();
        host.EnqueueByteReadResult(bytes, ByteReadResult.Success(bytes.Length, true));
        host.EnqueueCloseDescriptor();
        for (var i = 0; i < 8; i++)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(0, await RunAsync(host, command + " alias/../stream", CancellationToken.None));
        var lookup = Assert.Single(Assert.Single(host.ResolutionBatches));
        Assert.Equal("/alias/../stream", lookup.Path);
        Assert.Equal(FileLinkFollowing.Follow, lookup.LinkFollowing);
        Assert.Equal(lookup, Assert.Single(opens));
        Assert.Equal(Stream, Assert.Single(host.ClosedDescriptors));
        Assert.All(host.Appends, append => Assert.Equal(FileDescriptor.StdOut, append.Descriptor));
        Assert.Equal(expected, Utf8Text.Decode(host.Appends.SelectMany(append => append.Content).ToArray()));
    }

    [Theory]
    [InlineData("cat", 1)]
    [InlineData("grep -F x", 2)]
    [InlineData("rg -F x", 2)]
    public async Task FailedOpenIsNotRetried(string command, int status)
    {
        var opens = 0;
        var host = new TestOperationVisitor([])
        {
            PathResolutions = [Fifo],
            RecordAppends = true,
            OpenFifoOverride = (_, _) =>
            {
                opens++;
                return Task.FromResult(FileOpenResult.Failed(new OperationError("writer disappeared\n")));
            }
        };
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(status, await RunAsync(host, command + " /stream", CancellationToken.None));
        Assert.Equal(1, opens);
        Assert.Empty(host.ClosedDescriptors);
        Assert.Single(host.ResolutionBatches);
        var diagnostic = Assert.Single(host.Appends);
        Assert.Equal(FileDescriptor.StdErr, diagnostic.Descriptor);
        Assert.Contains("/stream: writer disappeared", Utf8Text.Decode(diagnostic.Content));
    }

    [Theory]
    [InlineData("head -n-1")]
    [InlineData("tail -c2")]
    [InlineData("cat")]
    [InlineData("grep -F hit")]
    [InlineData("rg -F hit")]
    public async Task CancellationWhileReadingClosesTheStream(string command)
    {
        using var cancel = new CancellationTokenSource();
        var host = new TestOperationVisitor([])
        {
            PathResolutions = [Fifo],
            OpenFifoOverride = (_, _) => Task.FromResult(FileOpenResult.Opened(Stream, readSize: null)),
            ReadOverride = token =>
            {
                cancel.Cancel();
                token.ThrowIfCancellationRequested();
                return ValueTask.FromResult(DescriptorReadBuffer.EndOfFile);
            }
        };
        host.EnqueueCloseDescriptor();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(host, command + " /stream", cancel.Token));
        Assert.Equal(Stream, Assert.Single(host.ClosedDescriptors));
    }

    [Theory]
    [InlineData("rg -qF hit /stream /buffered", 1)]
    [InlineData("rg -qF hit /buffered /stream", 0)]
    public async Task QuietSearchDoesNotMoveBufferedMatchesAcrossAStream(string command, int expectedOpens)
    {
        var files = new MockFileSystem();
        files.AddFile("/buffered", "hit\n");
        var buffered = await files.ResolveFileAsync(
            new FilePathLookup(new ShellPath("/buffered"), FileLinkFollowing.Follow), CancellationToken.None);
        var opens = 0;
        var host = new TestOperationVisitor([])
        {
            PathResolutions = expectedOpens == 1 ? [Fifo, buffered] : [buffered, Fifo],
            FileHost = files,
            OpenFifoOverride = (_, _) =>
            {
                opens++;
                return Task.FromResult(FileOpenResult.Opened(Stream, readSize: null));
            }
        };
        if (expectedOpens == 1)
        {
            host.EnqueueByteReadResult("hit\n"u8.ToArray(), ByteReadResult.Success(4, true));
            host.EnqueueCloseDescriptor();
        }

        Assert.Equal(0, await RunAsync(host, command, CancellationToken.None));
        Assert.Equal(expectedOpens, opens);
        Assert.Single(host.ClosedDescriptors);
        Assert.Equal(0, files.OpenFileCount);
    }

    [Theory]
    [InlineData("cat")]
    [InlineData("grep -F hit")]
    [InlineData("rg -F hit")]
    public async Task CancellationWhileWaitingForAWriterDoesNotTransferOwnership(string command)
    {
        using var cancel = new CancellationTokenSource();
        var host = new TestOperationVisitor([])
        {
            PathResolutions = [Fifo],
            OpenFifoOverride = (_, token) =>
            {
                cancel.Cancel();
                return Task.FromCanceled<FileOpenResult>(token);
            }
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(host, command + " /stream", cancel.Token));
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("grep -rF hit /dir")]
    [InlineData("rg -F hit /dir")]
    public async Task DirectoryEntryThatBecameAFifoIsNeverOpened(string command)
    {
        var host = new TestOperationVisitor([]) { PathResolutions = [Fifo], RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        host.EnqueueDirectoryEntries([new DirectoryEntry("changed", FilePathKind.File)]);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(2, await RunAsync(host, command, CancellationToken.None));
        Assert.Contains("Not a regular file", Utf8Text.Decode(Assert.Single(host.Appends).Content));
        Assert.Empty(host.ClosedDescriptors);
    }

    [Fact]
    public async Task WholeFileReaderUsesResolvedFifoAndPreservesRawLookup()
    {
        var lookup = new FilePathLookup(new ShellPath("/stream"), FileLinkFollowing.NoFollow);
        var host = new TestOperationVisitor([])
        {
            OpenFifoOverride = (path, _) =>
            {
                Assert.Equal(lookup, path);
                return Task.FromResult(FileOpenResult.Opened(Stream, readSize: null));
            }
        };
        host.EnqueueByteReadResult("x\n"u8.ToArray(), ByteReadResult.Success(2, true));
        host.EnqueueCloseDescriptor();

        Assert.Equal("x\n", await host.ReadFileAsync(lookup, Fifo, CancellationToken.None));
        Assert.Empty(host.ResolutionBatches);
        Assert.Equal(Stream, Assert.Single(host.ClosedDescriptors));
    }

    private static Task<int> RunAsync(IShellHost host, string command, CancellationToken cancellationToken)
    {
        var words = command.Split(' ');
        var invocation = new CommandInvocation(words[0], words.Skip(1).Select(ShellValue.FromText).ToArray(),
            ShellPath.Root, [], FileDescriptor.StdIn, FileDescriptor.StdOut, FileDescriptor.StdErr);
        return UnixToolRegistry.All.Factories[words[0]](invocation).ExecuteAsync(host, cancellationToken);
    }
}
