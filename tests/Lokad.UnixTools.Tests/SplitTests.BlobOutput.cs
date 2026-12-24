using Lokad.UnixTools.Hosting.Commands;
using Lokad.ContentAddr;
using Lokad.ContentAddr.Memory;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tests;

public sealed partial class SplitTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StagedOutputHoldsAdmittedBytesUntilUploadFinishes(bool failCommit)
    {
        var store = new TestContentStore(failCommit, failDispose: false);
        var budget = new MemoryGovernor(3 * 65536);
        var file = new BlobFileDescriptor(store, ReadOnlyMemory<byte>.Empty, includeSourceOnWrite: false)
        {
            MemoryBudget = budget,
            ForceBlobContent = true
        };
        var first = Enumerable.Repeat((byte)42, 65536).ToArray();
        await file.WriteAsync(first, CancellationToken.None);
        Array.Clear(first);
        await file.WriteAsync("end"u8.ToArray(), CancellationToken.None);
        Assert.Equal(3 * 65536, budget.PeakBytes);

        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.Writer.BeforeWriteAsync = async (data, token) =>
        {
            await release.Task.WaitAsync(token);
            Assert.Equal(65539, data.Length);
            Assert.False(data.Span[..65536].ContainsAnyExcept((byte)42));
            Assert.True(data.Span[65536..].SequenceEqual("end"u8));
        };
        var close = file.CloseAsync(CancellationToken.None).AsTask();
        try
        {
            Assert.False(close.IsCompleted);
            Assert.Equal(2 * 65536, budget.ReservedBytes);
        }
        finally { release.SetResult(); }

        if (failCommit)
            Assert.Same(store.Writer.CommitFailure, await Assert.ThrowsAsync<IOException>(() => close));
        else
            Assert.True(await close);
        Assert.Equal(1, store.Writer.WriteCount);
        Assert.Equal(1, store.Writer.DisposeCount);
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Split_PublishesCompletedChunksAsBlobs(bool standardInput, bool byteMode)
    {
        // Exercise many small outputs, read-buffer boundaries, the inline threshold and a final partial line.
        const int readBufferSize = 64 * 1024;
        int[] lengths = byteMode ? [readBufferSize + 1, readBufferSize + 1, 3]
            : [..Enumerable.Repeat(16 * 1024, 32), readBufferSize - 1, readBufferSize, readBufferSize + 1,
            1024 * 1024, 2 * 1024 * 1024, 3];
        var chunks = lengths.Select(length => Enumerable.Repeat((byte)0xFF, length).ToArray()).ToArray();
        foreach (var chunk in chunks[..^1])
            chunk[^1] = (byte)'\n';
        var input = chunks.SelectMany(chunk => chunk).ToArray();
        var store = new TestContentStore(failCommit: false, failDispose: false);
        var host = new BasicShellHost(TreeSource.Source(
            TreeSource.File("input", input), TreeSource.File("part-aa", "previous content")), StandardShellTools.Registry, store, ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        if (standardInput)
            host.SetStandardInput(input);
        var command = CreateSplit(byteMode ? "-b" : "-l", byteMode ? "65537" : "1",
            standardInput ? "-" : "/input", "/part-");

        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));

        Assert.Empty(host.StandardError.TextContent);
        Assert.Equal(chunks.Length, store.Writers.Count);
        for (var index = 0; index < chunks.Length; index++)
        {
            var expected = chunks[index];
            var writer = store.Writers[index];
            Assert.Equal(1, writer.CommitCount);
            Assert.Equal(1, writer.DisposeCount);
            // Small chunks are uploaded in one write, not one RPC per input buffer.
            if (expected.Length <= 1024 * 1024)
                Assert.Equal(1, writer.WriteCount);

            // Inspect the live tree before any diff can upload retained inline data.
            var path = $"/part-{(char)('a' + index / 26)}{(char)('a' + index % 26)}";
            var content = await host.FileTree.GetFileContentAsync(path, CancellationToken.None);
            Assert.Equal(FileContentSourceKind.Blob, content.Kind);
            Assert.False(content.HasInlineContent);
            Assert.Equal(expected.Length, content.ContentSize);
            using var source = await Assert.IsAssignableFrom<IReadBlobRef>(content.Blob).OpenAsync(CancellationToken.None);
            using var output = new MemoryStream();
            await source.CopyToAsync(output);
            Assert.Equal(expected, output.ToArray());
        }
        Assert.False(host.FileTree.TryGetDiffForPath("/input", out _));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Split_PublicationFailureReleasesWriterAndPreservesProviderDetail(bool failCommit, bool byteMode)
    {
        var store = new TestContentStore(failCommit, failDispose: true);
        var expected = failCommit ? store.Writer.CommitFailure : new IOException("write failed");
        if (!failCommit)
            store.Writer.BeforeWrite = () => throw expected;
        var host = new BasicShellHost(TreeSource.Source(TreeSource.File("input", "content")), StandardShellTools.Registry, store, ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        var command = byteMode ? CreateSplit("-b", "3", "/input") : CreateSplit("/input");

        Assert.Equal(1, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal($"split: xaa: {expected.Message}\n", host.StandardError.TextContent);
        Assert.Equal(1, Assert.Single(store.Writers).DisposeCount);
        Assert.False(host.FileTree.TryGetDiffForPath("/input", out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Split_CancellationReleasesWriter(bool byteMode)
    {
        using var cancellation = new CancellationTokenSource();
        var store = new TestContentStore(failCommit: false, failDispose: false);
        store.Writer.BeforeWrite = () =>
        {
            // Cancel after the inline buffer has spilled to an installed writer.
            if (store.Writer.BytesWritten > 1024 * 1024)
                cancellation.Cancel();
        };
        var host = new BasicShellHost(TreeSource.Source(TreeSource.File("input", new byte[2 * 1024 * 1024])),
            StandardShellTools.Registry, store, ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        var command = byteMode ? CreateSplit("-b", "3M", "/input") : CreateSplit("/input");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => command.ExecuteAsync(host, cancellation.Token));

        Assert.Equal(1, Assert.Single(store.Writers).DisposeCount);
        Assert.False(host.FileTree.TryGetDiffForPath("/input", out _));
    }

    private static Split CreateSplit(params string[] arguments) =>
        Assert.IsType<Split>(Split.TryParse(new CommandInvocation("split", arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));
}
