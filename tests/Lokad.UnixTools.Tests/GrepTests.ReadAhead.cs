using Lokad.ContentAddr;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public partial class GrepTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Grep_OverlapsSmallOpensWithBoundedSlotsAndOrderedOutput(bool recursive)
    {
        var store = new MemoryStore();
        var data = "hit\n"u8.ToArray();
        var blob = store[(await store.WriteAsync(data, CancellationToken.None)).Hash];
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var streams = Enumerable.Range(0, 8).Select(i => new OutputSearchStream(data, false)
        {
            ReadGate = i == 0 ? release.Task : Task.CompletedTask
        }).ToArray();
        var inputs = streams.Select(stream => new ObservedBlob(blob, false) { ContentStream = stream }).ToArray();
        var host = new BasicShellHost(TreeSource.Source(inputs.Select((input, i) =>
            TreeSource.BlobFile($"{i}", data.Length, input)).ToArray()),
            StandardShellTools.Registry, store, ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var search = host.RunAsync(recursive ? "grep -r hit /" : "grep hit /0 /1 /2 /3 /4 /5 /6 /7", cancellation.Token);
        try
        {
            await streams[0].ReadStarted.Task.WaitAsync(cancellation.Token);
            Assert.Equal([1, 1, 1, 1, 0, 0, 0, 0], inputs.Select(input => input.OpenCount));
            Assert.All(streams, stream => Assert.Equal(0, stream.CloseCount));
            Assert.Empty(host.StandardOutput.TextContent);
        }
        finally
        {
            release.TrySetResult();
            await search;
        }

        Assert.Equal(0, (await search).ExitCode);
        Assert.Equal(string.Concat(Enumerable.Range(0, 8).Select(i => $"/{i}:hit\n")), host.StandardOutput.TextContent);
        Assert.All(streams, stream => Assert.Equal(1, stream.CloseCount));
    }

    [Theory]
    [InlineData("-q", 0)]
    [InlineData("-l", 1)]
    [InlineData("-m1", 1)]
    public async Task Grep_EarlyMatchModesKeepSequentialStreaming(string option, int laterOpens)
    {
        var store = new MemoryStore();
        var data = System.Text.Encoding.UTF8.GetBytes("hit\n" + new string('x', 100_000));
        var inner = store[(await store.WriteAsync(data, CancellationToken.None)).Hash];
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stream = new OutputSearchStream(data, false) { ReadGate = release.Task };
        var first = new ObservedBlob(inner, false) { ContentStream = stream };
        var later = new ObservedBlob(inner, false);
        var host = new BasicShellHost(TreeSource.Source(
            TreeSource.BlobFile("first", data.Length, first), TreeSource.BlobFile("later", data.Length, later)),
            StandardShellTools.Registry, store, ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var search = host.RunAsync($"grep {option} hit /first /later", cancellation.Token);
        try
        {
            await stream.ReadStarted.Task.WaitAsync(cancellation.Token);
            Assert.Equal(0, later.OpenCount);
        }
        finally
        {
            release.TrySetResult();
            await search;
        }

        Assert.Equal(0, (await search).ExitCode);
        Assert.Equal(1, stream.ReadCount);
        Assert.Equal(1, stream.CloseCount);
        Assert.Equal(laterOpens, later.OpenCount);
    }

    [Fact]
    public async Task Grep_CancellationObservesEveryPendingOpen()
    {
        var store = new MemoryStore();
        var inner = store[(await store.WriteAsync("hit\n"u8.ToArray(), CancellationToken.None)).Hash];
        var inputs = Enumerable.Range(0, 8).Select(_ => new ObservedBlob(inner, true)).ToArray();
        var host = new BasicShellHost(TreeSource.Source(inputs.Select((input, i) =>
            TreeSource.BlobFile($"{i}", 4, input)).ToArray()),
            StandardShellTools.Registry, store, ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        using var cancellation = new CancellationTokenSource();
        var search = host.RunAsync("grep -r hit /", cancellation.Token);
        try
        {
            await inputs[3].OpenStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally
        {
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => search);
        }

        Assert.Equal([1, 1, 1, 1, 0, 0, 0, 0], inputs.Select(input => input.OpenCount));
        Assert.Equal([1, 1, 1, 1, 0, 0, 0, 0], inputs.Select(input => input.CancelledOpenCount));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Grep_OutputStopCancelsPendingOpensAndClosesUnselectedDescriptors(bool outputFailure, bool cancellationFailure)
    {
        var store = new MemoryStore();
        var data = "hit\nhit\n"u8.ToArray();
        var inner = store[(await store.WriteAsync(data, CancellationToken.None)).Hash];
        var selectedStream = new OutputSearchStream(data, false);
        var discardedStream = new OutputSearchStream(data, true);
        var blocked = new ObservedBlob(inner, true)
        {
            CancellationFailure = cancellationFailure ? new IOException("unselected cancellation failed") : null
        };
        var later = new ObservedBlob(inner, false);
        var fileHost = new BasicShellHost(TreeSource.Source(
            TreeSource.BlobFile("a", data.Length, new ObservedBlob(inner, false) { ContentStream = selectedStream }),
            TreeSource.BlobFile("b", data.Length, blocked),
            TreeSource.BlobFile("c", data.Length, new ObservedBlob(inner, false) { ContentStream = discardedStream }),
            TreeSource.BlobFile("d", data.Length, new ObservedBlob(inner, false) { OpenFailure = new IOException("unselected") }),
            TreeSource.BlobFile("e", data.Length, later)), StandardShellTools.Registry, store, ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        var host = new TestOperationVisitor([]) { FileHost = fileHost, RecordAppends = true };
        foreach (var _ in Enumerable.Range(0, 5))
            host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueueAppendResult(outputFailure ? DescriptorWriteResult.WriteFailure : DescriptorWriteResult.Closed);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "hit", "/a", "/b", "/c", "/d", "/e")));

        Assert.Equal(outputFailure ? 2 : 141, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("/a:hit\n", Utf8Text.Decode(Assert.Single(host.Appends).Content));
        Assert.Equal(1, selectedStream.CloseCount);
        Assert.Equal(1, discardedStream.CloseCount);
        Assert.Equal(1, blocked.CancelledOpenCount);
        Assert.Equal(0, later.OpenCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Grep_SelectedOpenFailuresKeepOperandOrderAndSilentPolicy(bool silent)
    {
        var store = new MemoryStore();
        var inner = store[(await store.WriteAsync("hit\n"u8.ToArray(), CancellationToken.None)).Hash];
        var host = new BasicShellHost(TreeSource.Source(
            TreeSource.BlobFile("first", 4, inner),
            TreeSource.BlobFile("failed", 4, new ObservedBlob(inner, false) { OpenFailure = new IOException("selected version expired") }),
            TreeSource.BlobFile("last", 4, inner)), StandardShellTools.Registry, store, ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));

        var result = await host.RunAsync($"grep {(silent ? "-s " : "")}hit /first /failed /last 2>&1", CancellationToken.None);

        Assert.Equal(2, result.ExitCode);
        Assert.Equal("/first:hit\n" + (silent ? "" : "grep: /failed: selected version expired\n") + "/last:hit\n",
            host.StandardOutput.TextContent);
    }

    [Fact]
    public async Task Grep_OutputStopDrainsPendingFilesBeforeListingAnotherDirectory()
    {
        var store = new MemoryStore();
        var data = "hit\n"u8.ToArray();
        var inner = store[(await store.WriteAsync(data, CancellationToken.None)).Hash];
        var stream = new OutputSearchStream(data, false);
        var fileHost = new BasicShellHost(TreeSource.Source(
            TreeSource.BlobFile("first", data.Length, new ObservedBlob(inner, false) { ContentStream = stream }),
            TreeSource.Directory("later", TreeSource.File("unvisited", data))),
            StandardShellTools.Registry, store, ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        var listing = await fileHost.ListDirectoryAsync(new FilePathLookup(ShellPath.Root, FileLinkFollowing.Follow),
            DirectoryMetadataRequest.None, DirectorySnapshotRequest.CaptureAvailable, DirectoryAccessPattern.SingleDirectory, CancellationToken.None);
        var host = new TestOperationVisitor([]) { FileHost = fileHost, RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        host.EnqueueDirectoryEntries(listing.Entries.ToArray());
        host.EnqueueAppendResult(DescriptorWriteResult.Closed);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "-r", "hit", "/")));

        Assert.Equal(141, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Single(host.DirectoryListingRequests);
        Assert.Equal("/first:hit\n", Utf8Text.Decode(Assert.Single(host.Appends).Content));
        Assert.Equal(1, stream.CloseCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Grep_LargeAndUnknownSizeFilesStayOutsideReadAhead(bool unknownSize)
    {
        var store = new MemoryStore();
        var data = "hit\n"u8.ToArray();
        var inner = store[(await store.WriteAsync(data, CancellationToken.None)).Hash];
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stream = new OutputSearchStream(data, false) { ReadGate = release.Task };
        var later = new ObservedBlob(inner, false);
        var host = new BasicShellHost(TreeSource.Source(
            TreeSource.BlobFile("first", data.Length, new ObservedBlob(inner, false) { ContentStream = stream }),
            new FileTreeSourceFile("later", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch,
                unknownSize ? FileTreeContentHandle.FromReference(new UnknownSizeReference(later))
                    : new FileTreeContentHandle(1024 * 1024, inMemory: null, later))),
            StandardShellTools.Registry, store, ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var search = host.RunAsync("grep hit /first /later", cancellation.Token);
        try
        {
            await stream.ReadStarted.Task.WaitAsync(cancellation.Token);
            Assert.Equal(0, later.OpenCount);
        }
        finally
        {
            release.TrySetResult();
            await search;
        }

        Assert.Equal(0, (await search).ExitCode);
        Assert.Equal("/first:hit\n/later:hit\n", host.StandardOutput.TextContent);
        Assert.Equal(1, later.OpenCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Grep_LaterLookupFailurePreservesEarlierOutput(bool stopOutput)
    {
        var host = new MockFileSystem
        {
            PreparedReadsAreBuffered = false,
            AppendRemainsOpen = !stopOutput
        };
        host.AddFile("/input/first", "hit\n");
        host.AddFile("/input/second", "miss\n");
        var resolutions = 0;
        host.AfterResolveFiles = () =>
        {
            if (++resolutions == 2)
                throw new IOException("later provider lookup failed");
        };
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "hit", "/input/first", "/input/second")));

        if (stopOutput)
            Assert.Equal(141, await tool.ExecuteAsync(host, CancellationToken.None));
        else
        {
            var failure = await Assert.ThrowsAsync<IOException>(() => tool.ExecuteAsync(host, CancellationToken.None));
            Assert.Equal("later provider lookup failed", failure.Message);
        }
        Assert.Equal("/input/first:hit\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Grep_LazyCaptureFailuresKeepDiagnosticsAndSiblingSearch(bool silent)
    {
        var host = new MockFileSystem
        {
            PreparedReadsAreBuffered = false,
            IncludeListingSnapshots = false
        };
        host.AddFile("/input/first", "hit\n");
        host.AddFile("/input/second", "miss\n");
        host.AddFile("/input/third", "hit\n");
        host.BeforeGetPathInfo = path =>
        {
            if (path.Path == "/input/second")
                throw new IOException("later provider lookup failed");
        };
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", silent ? "-rs" : "-r", "hit", "/input")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("/input/first:hit\n/input/third:hit\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(silent ? "" : "grep: /input/second: later provider lookup failed\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(new[] { 1, 3, 1, 1, 1 }, host.ResolutionBatches.Select(batch => batch.Count));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Grep_CancelledLookupDoesNotDrainQueuedFiles()
    {
        using var cancellation = new CancellationTokenSource();
        var host = new MockFileSystem { PreparedReadsAreBuffered = false };
        host.AddFile("/first", "hit\n");
        host.AddFile("/second", "miss\n");
        var resolutions = 0;
        host.AfterResolveFiles = () =>
        {
            if (++resolutions == 2)
            {
                cancellation.Cancel();
                cancellation.Token.ThrowIfCancellationRequested();
            }
        };
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "hit", "/first", "/second")));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, cancellation.Token));

        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.ReadCallCount);
        Assert.Equal(0, host.OpenFileCount);
    }

    private sealed class UnknownSizeReference(IReadBlobRef blob) : FileContentReference(null)
    {
        public override async Task<Stream?> TryOpenReadAsync(CancellationToken cancellationToken) =>
            await blob.OpenAsync(cancellationToken);
    }
}
