using System.IO.Compression;
using Lokad.ContentAddr;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed partial class GzipTests
{
    [Fact]
    public async Task Compression_KeepsBlobReadRequestsBatched()
    {
        var readCalls = 0;
        using var input = new TestContentReadStream(throwOnDispose: false)
        {
            BeforeRead = _ => readCalls++
        };
        input.SetLength(8 * 1024 * 1024);
        var store = new MemoryStore();
        var stored = await store.WriteAsync(input.GetBuffer().AsMemory(0, (int)input.Length), CancellationToken.None);
        var source = new StreamBlobRef(_ => Task.FromResult<Stream>(input), input.Length, stored.Hash, _ => Task.FromResult<IReadOnlyList<Hash>>([]));
        var host = new BasicShellHost(TreeSource.Source(TreeSource.BlobFile("input", input.Length, source)),
            StandardShellTools.Registry, store, ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        var command = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation("gzip", "-k", "/input")));

        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        // Azure's async blob reads issue one range request per nonempty read. Preserve the
        // previous 128 KiB batching: at most 64 data reads plus one EOF read for 8 MiB.
        Assert.InRange(readCalls, 1, 65);
    }

    [Theory]
    [InlineData("--fast", false)]
    [InlineData("--fast", true)]
    [InlineData("--best", false)]
    [InlineData("--best", true)]
    public async Task Compression_PublishesFilesAsBlobsWithBatchedUploads(string level, bool keep)
    {
        var randomContent = new byte[2 * 1024 * 1024];
        new Random(42).NextBytes(randomContent);
        var smallContent = randomContent[..(16 * 1024)];
        (string Path, byte[] Content)[] files =
        [
            ..Enumerable.Range(0, 32).Select(i => ($"file-{i}", smallContent)),
            ("empty", []),
            ("block-boundary", randomContent[..(128 * 1024)]),
            ("large", randomContent),
            ("compressible", new byte[randomContent.Length])
        ];
        var inputs = new MemoryStore();
        var sources = new List<FileTreeSourceNode>();
        foreach (var (path, bytes) in files)
        {
            var blob = await inputs.WriteAsync(bytes, CancellationToken.None);
            sources.Add(TreeSource.BlobFile(path, blob.Size, inputs[blob.Hash]));
        }
        sources.Add(TreeSource.File("file-0.gz", "previous content"));
        sources.Add(TreeSource.File("empty.gz", "previous content"));
        var store = new TestContentStore(failCommit: false, failDispose: false);
        var host = new BasicShellHost(TreeSource.Source(sources.ToArray()), StandardShellTools.Registry, store, ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        store.Writer.BeforeCommit = () => Assert.False(host.FileTree.TryGetDiffForPath("/file-0", out _));
        var arguments = new List<string> { level };
        if (keep)
            arguments.Add("-k");
        arguments.AddRange(files.Select(file => "/" + file.Path));
        var command = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation("gzip", arguments.ToArray())));

        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.StandardError.TextContent);
        Assert.Equal(files.Length, store.Writers.Count);
        for (var index = 0; index < files.Length; index++)
        {
            var (path, expected) = files[index];
            // Inspect the live tree: obtaining a diff could hide retained inline buffers.
            var content = await host.FileTree.GetFileContentAsync("/" + path + ".gz", CancellationToken.None);
            Assert.Equal(FileContentSourceKind.Blob, content.Kind);
            Assert.False(content.HasInlineContent);
            var writer = store.Writers[index];
            Assert.Equal(content.ContentSize, writer.BytesWritten);
            Assert.Equal(1, writer.CommitCount);
            Assert.Equal(1, writer.DisposeCount);
            if (content.ContentSize <= 1024 * 1024)
                Assert.Equal(content.ContentSize == 0 ? 0 : 1, writer.WriteCount);
            else
                // Coalesce the compressor's small writes before they become storage RPCs.
                Assert.InRange(writer.WriteCount, 1, 4 + expected.Length / (32 * 1024));

            using var input = await Assert.IsAssignableFrom<IReadBlobRef>(content.Blob).OpenAsync(CancellationToken.None);
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            await gzip.CopyToAsync(output);
            Assert.Equal(expected, output.ToArray());
            var original = await host.GetPathInfoAsync(new FilePathLookup(new ShellPath("/" + path), FileLinkFollowing.Follow), FilePathInfoRequest.Metadata, CancellationToken.None);
            Assert.Equal(keep ? FilePathKind.File : FilePathKind.Missing, original.Kind);
        }
    }

    [Theory]
    [InlineData("gunzip", false)]
    [InlineData("gunzip", true)]
    [InlineData("gzip", false)]
    [InlineData("gzip", true)]
    public async Task Decompression_PublishesFilesAsBlobsBeforeDeletingOriginals(string commandName, bool keep)
    {
        var smallContent = Enumerable.Range(0, 16 * 1024).Select(i => (byte)i).ToArray();
        (string Path, byte[] Content)[] files =
        [
            ..Enumerable.Range(0, 32).Select(i => ($"file-{i}", smallContent)),
            ("empty", []),
            ("at-inline-limit", new byte[1024 * 1024]),
            ("large", new byte[2 * 1024 * 1024])
        ];
        var store = new TestContentStore(failCommit: false, failDispose: false);
        var host = new BasicShellHost(TreeSource.Source(
            [..files.Select(file => TreeSource.File(file.Path + ".gz", CompressBytes(file.Content))),
                TreeSource.File("file-0", "previous content"), TreeSource.File("empty", "previous content")]),
                StandardShellTools.Registry, store, ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        store.Writer.BeforeCommit = () => Assert.False(host.FileTree.TryGetDiffForPath("/file-0.gz", out _));
        var arguments = new List<string>();
        if (commandName == "gzip")
            arguments.Add("-d");
        if (keep)
            arguments.Add("-k");
        arguments.AddRange(files.Select(file => "/" + file.Path + ".gz"));
        var command = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation(commandName, arguments.ToArray())));

        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.StandardError.TextContent);
        Assert.Equal(files.Length, store.Writers.Count);
        for (var index = 0; index < files.Length; index++)
        {
            var (path, expected) = files[index];
            var writer = store.Writers[index];
            Assert.Equal(1, writer.CommitCount);
            Assert.Equal(1, writer.DisposeCount);
            if (expected.Length <= 1024 * 1024)
                Assert.Equal(expected.Length == 0 ? 0 : 1, writer.WriteCount);

            // Check the live tree, before a diff could upload a copy of retained inline data.
            var content = await host.FileTree.GetFileContentAsync("/" + path, CancellationToken.None);
            Assert.Equal(FileContentSourceKind.Blob, content.Kind);
            Assert.False(content.HasInlineContent);
            Assert.Equal(expected.Length, content.ContentSize);
            using var input = await Assert.IsAssignableFrom<IReadBlobRef>(content.Blob).OpenAsync(CancellationToken.None);
            using var output = new MemoryStream();
            await input.CopyToAsync(output);
            Assert.Equal(expected, output.ToArray());
            var original = await host.GetPathInfoAsync(new FilePathLookup(new ShellPath("/" + path + ".gz"), FileLinkFollowing.Follow), FilePathInfoRequest.Metadata, CancellationToken.None);
            Assert.Equal(keep ? FilePathKind.File : FilePathKind.Missing, original.Kind);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task FileOutput_StoreFailurePreservesOriginalAndReleasesWriter(bool failCommit, bool decompress)
    {
        var store = new TestContentStore(failCommit, failDispose: true);
        if (!failCommit)
            store.Writer.BeforeWrite = () => throw new IOException("write failed");
        var path = decompress ? "/file.gz" : "/file";
        var content = decompress ? CompressBytes("content"u8.ToArray()) : "content"u8.ToArray();
        var host = new BasicShellHost(TreeSource.Source(TreeSource.File(path[1..], content)), StandardShellTools.Registry, store, ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        var command = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation(decompress ? "gunzip" : "gzip", path)));

        Assert.Equal(1, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal($"gzip: {(decompress ? "/file" : "/file.gz")}: {(failCommit ? "commit failed" : "write failed")}\n", host.StandardError.TextContent);
        Assert.Equal(1, Assert.Single(store.Writers).DisposeCount);
        Assert.False(host.FileTree.TryGetDiffForPath(path, out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Decompression_CorruptInputPreservesOriginalEvenIfCleanupFails(bool failCleanup)
    {
        var compressed = CompressBytes("content"u8.ToArray());
        compressed[^8] ^= 0xff; // Corrupt the CRC in the gzip trailer.
        var store = new TestContentStore(failCommit: failCleanup, failDispose: failCleanup);
        var host = new BasicShellHost(TreeSource.Source(TreeSource.File("file.gz", compressed)), StandardShellTools.Registry, store, ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        var command = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation("gunzip", "/file.gz")));

        Assert.Equal(1, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("gzip: invalid compressed data -- format violated\n", host.StandardError.TextContent);
        Assert.Equal(1, Assert.Single(store.Writers).DisposeCount);
        Assert.False(host.FileTree.TryGetDiffForPath("/file.gz", out _));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FileOutput_CancellationPreservesOriginalAndReleasesWriter(bool decompress)
    {
        using var cancellation = new CancellationTokenSource();
        var store = new TestContentStore(failCommit: false, failDispose: false);
        store.Writer.BeforeWrite = () =>
        {
            // Cancel after the inline buffer has spilled to an installed writer.
            if (store.Writer.BytesWritten > 1024 * 1024)
                cancellation.Cancel();
        };
        var bytes = new byte[2 * 1024 * 1024];
        new Random(42).NextBytes(bytes);
        var path = decompress ? "/file.gz" : "/file";
        var host = new BasicShellHost(TreeSource.Source(TreeSource.File(path[1..], decompress ? CompressBytes(bytes) : bytes)),
            StandardShellTools.Registry, store, ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        var command = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation(decompress ? "gunzip" : "gzip", path)));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => command.ExecuteAsync(host, cancellation.Token));
        Assert.Equal(1, Assert.Single(store.Writers).DisposeCount);
        Assert.False(host.FileTree.TryGetDiffForPath(path, out _));
    }
}
