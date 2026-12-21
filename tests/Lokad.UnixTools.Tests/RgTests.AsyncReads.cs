using Lokad.UnixTools.Files;
using Lokad.ContentAddr;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    [Theory]
    [InlineData(false, FileReadOpenMode.Deferred)]
    [InlineData(true, FileReadOpenMode.Deferred)]
    [InlineData(true, FileReadOpenMode.Immediate)]
    public async Task HostReadOpening_PreservesBlobRetrievalTiming(bool preparedOpen, FileReadOpenMode mode)
    {
        var store = new MemoryStore();
        var content = "original\n"u8.ToArray();
        var blob = new ObservedBlob(store[(await store.WriteAsync(content, CancellationToken.None)).Hash], delayOpen: false);
        await using var host = new RgTestHost(TreeSource.Source(TreeSource.BlobFile("input", content.Length, blob))).Host;
        var path = new ShellPath("/input");
        var prepared = Assert.IsAssignableFrom<FileSnapshot>((await host.ResolveFileAsync(new FilePathLookup(path, FileLinkFollowing.Follow), CancellationToken.None)).File?.Snapshot);
        Assert.Equal(0, blob.OpenCount);

        var opened = preparedOpen
            ? await host.OpenReadAsync(prepared, mode, CancellationToken.None)
            : await host.OpenFileAsync(new FilePathLookup(path, FileLinkFollowing.Follow), CancellationToken.None);
        var descriptor = Assert.IsType<FileDescriptor>(opened.FileDescriptor);
        try
        {
            Assert.Equal(content.Length, opened.ReadSize);
            Assert.Equal(mode == FileReadOpenMode.Immediate ? 1 : 0, blob.OpenCount);
            Assert.Equal(content, (await host.ReadLinesAsync(descriptor, 1, CancellationToken.None)).Content.ToArray());
            Assert.Equal(1, blob.OpenCount);
        }
        finally
        {
            await host.CloseDescriptorAsync(descriptor);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rg_CompletesAfterPendingReadIsReleased(bool large)
    {
        var store = new MemoryStore();
        var content = "hello\n"u8.ToArray();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stream = new OutputSearchStream(content, failOnClose: false) { ReadGate = release.Task };
        var blob = new ObservedBlob(store[(await store.WriteAsync(content, CancellationToken.None)).Hash], delayOpen: false)
        {
            ContentStream = stream
        };
        await using var fileSystem = new RgTestHost(TreeSource.Source(
            TreeSource.BlobFile("blob.txt", large ? 1024 * 1024 : content.Length, blob),
            TreeSource.File("inline.txt", content)));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var search = fileSystem.Host.RunAsync("rg -F hello /", cancellation.Token);
        try
        {
            await stream.ReadStarted.Task.WaitAsync(cancellation.Token);
            Assert.False(search.IsCompleted);
        }
        finally
        {
            release.TrySetResult();
            await search;
        }

        Assert.Equal(0, (await search).ExitCode);
        Assert.Equal(new[] { "/blob.txt:hello", "/inline.txt:hello" },
            fileSystem.GetOutput(FileDescriptor.StdOut).Split('\n', StringSplitOptions.RemoveEmptyEntries).Order());
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, stream.CancelledReadCount);
        Assert.Equal(1, stream.CloseCount);
    }

    [Fact]
    public async Task Rg_InlineQuietMatchAvoidsMixedReads()
    {
        var store = new MemoryStore();
        var content = "hello\n"u8.ToArray();
        var inner = store[(await store.WriteAsync(content, CancellationToken.None)).Hash];
        var small = new ObservedBlob(inner, delayOpen: true);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stream = new OutputSearchStream(content, failOnClose: false) { ReadGate = release.Task };
        var large = new ObservedBlob(inner, delayOpen: false) { ContentStream = stream };
        var files = Enumerable.Range(0, 20)
            .Select(index => TreeSource.BlobFile($"small{index}.txt", content.Length, small));
        await using var fileSystem = new RgTestHost(TreeSource.Source([
            .. files,
            TreeSource.BlobFile("large.txt", 1024 * 1024, large),
            TreeSource.File("inline.txt", content)]));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var result = await fileSystem.Host.RunAsync("rg -q -F hello /", cancellation.Token);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(0, small.OpenCount);
        Assert.Equal(0, small.CancelledOpenCount);
        Assert.Equal(0, stream.ReadCount);
        Assert.Equal(0, stream.CancelledReadCount);
        Assert.Equal(0, stream.CloseCount);
        Assert.False(release.Task.IsCompleted);
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }
}
