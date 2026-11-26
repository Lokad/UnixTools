using System.Formats.Tar;
using Lokad.ContentAddr;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tree;

namespace Lokad.UnixTools.Tests;

public sealed partial class TarTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Tar_ExtractionPublishesEachFileAsABlob(bool gzip, bool standardInput)
    {
        var smallContent = Enumerable.Range(0, 16 * 1024).Select(i => (byte)i).ToArray();
        (string Path, byte[] Content)[] files =
        [
            ..Enumerable.Range(0, 32).Select(i => ($"file-{i}.bin", smallContent)),
            ("empty", []),
            ("large", new byte[2 * 1024 * 1024])
        ];
        var entries = files.Select(file => new UstarTarEntry(TarEntryType.RegularFile, file.Path)
        {
            DataStream = new MemoryStream(file.Content, writable: false)
        }).ToArray();
        var archive = await CreateArchiveAsync(entries);
        foreach (var entry in entries)
            entry.DataStream?.Dispose();
        if (gzip)
            archive = CompressArchive(archive);

        var store = new TestContentStore(failCommit: false, failDispose: false);
        var host = new BasicShellHost(TreeSource.Source(
            TreeSource.File("archive.tar", archive),
            TreeSource.File("file-0.bin", new byte[smallContent.Length + 1]),
            TreeSource.File("empty", "previous content")), StandardShellTools.Registry, store, ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        if (standardInput)
            host.SetStandardInput(archive);
        var command = Assert.IsType<Tar>(Tar.TryParse(Invocation(
            "tar", gzip ? "-xzf" : "-xf", standardInput ? "-" : "/archive.tar")));

        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.StandardError.TextContent);
        Assert.Equal(files.Length, store.Writers.Count);
        for (var index = 0; index < files.Length; index++)
        {
            var (path, expected) = files[index];
            var writer = store.Writers[index];
            Assert.Equal(1, writer.CommitCount);
            Assert.Equal(1, writer.DisposeCount);
            if (expected.Length <= smallContent.Length)
                Assert.Equal(expected.Length == 0 ? 0 : 1, writer.WriteCount);

            // Inspect the live tree: uploading a diff alone can leave inline bytes retained.
            var content = await host.FileTree.GetFileContentAsync("/" + path, CancellationToken.None);
            Assert.Equal(FileContentSourceKind.Blob, content.Kind);
            Assert.False(content.HasInlineContent);
            Assert.Equal(expected.Length, content.ContentSize);
            using var input = await Assert.IsAssignableFrom<IReadBlobRef>(content.Blob).OpenAsync(CancellationToken.None);
            using var output = new MemoryStream();
            await input.CopyToAsync(output);
            Assert.Equal(expected, output.ToArray());
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tar_ExtractionReportsStoreFailureAndReleasesWriter(bool failCommit)
    {
        var store = new TestContentStore(failCommit, failDispose: true);
        if (!failCommit)
            store.Writer.BeforeWrite = () => throw new IOException("write failed");
        using var data = new MemoryStream("content"u8.ToArray());
        var archive = await CreateArchiveAsync(new UstarTarEntry(TarEntryType.RegularFile, "file") { DataStream = data });
        var host = new BasicShellHost(TreeSource.Source(TreeSource.File("archive.tar", archive)), StandardShellTools.Registry, store, ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        var command = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-xf", "/archive.tar")));

        Assert.Equal(1, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains(failCommit ? "commit failed" : "write failed", host.StandardError.TextContent);
        Assert.Equal(1, Assert.Single(store.Writers).DisposeCount);
    }

    [Fact]
    public async Task Tar_ExtractionCancellationReleasesWriter()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new TestContentStore(failCommit: false, failDispose: false);
        store.Writer.BeforeWrite = () =>
        {
            // Cancel after the inline buffer has spilled to an installed writer.
            if (store.Writer.BytesWritten > 1024 * 1024)
                cancellation.Cancel();
        };
        using var data = new MemoryStream(new byte[2 * 1024 * 1024]);
        var archive = await CreateArchiveAsync(new UstarTarEntry(TarEntryType.RegularFile, "file") { DataStream = data });
        var host = new BasicShellHost(TreeSource.Source(TreeSource.File("archive.tar", archive)), StandardShellTools.Registry, store, ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        var command = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-xf", "/archive.tar")));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => command.ExecuteAsync(host, cancellation.Token));
        Assert.Equal(1, Assert.Single(store.Writers).DisposeCount);
    }
}
