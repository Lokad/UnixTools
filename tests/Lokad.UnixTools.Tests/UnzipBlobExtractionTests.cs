using System.IO.Compression;
using Lokad.ContentAddr;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tree;

namespace Lokad.UnixTools.Tests;

public sealed class UnzipBlobExtractionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Extraction_PublishesEachFileAsABlob(bool standardInput)
    {
        var smallContent = Enumerable.Range(0, 16 * 1024).Select(i => (byte)i).ToArray();
        (string Path, byte[] Content)[] files =
        [
            ..Enumerable.Range(0, 32).Select(i => ($"file-{i}.bin", smallContent)),
            ("empty", []),
            ("at-inline-limit", new byte[1024 * 1024]),
            ("large", new byte[2 * 1024 * 1024])
        ];
        var archive = CreateArchive(files);
        var store = new TestContentStore(failCommit: false, failDispose: false);
        var host = new BasicShellHost(TreeSource.Source(
            TreeSource.File("archive.zip", archive),
            TreeSource.File("file-0.bin", new byte[smallContent.Length + 1])), StandardShellTools.Registry, store, ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        if (standardInput)
            host.SetStandardInput(archive);
        var command = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation(
            "unzip", "-qo", standardInput ? "-" : "/archive.zip")));

        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.StandardError.TextContent);
        Assert.Equal(files.Length, store.Writers.Count);
        Assert.All(store.Writers, writer =>
        {
            Assert.Equal(1, writer.CommitCount);
            Assert.Equal(1, writer.DisposeCount);
        });
        for (var index = 0; index < files.Length; index++)
        {
            var (path, expected) = files[index];
            var writer = store.Writers[index];
            Assert.Equal(expected.Length, writer.BytesWritten);
            // Small members used to upload once when the shell diff was persisted.
            // Keep that batching while releasing their inline contents on close.
            if (expected.Length <= 1024 * 1024)
                Assert.Equal(expected.Length == 0 ? 0 : 1, writer.WriteCount);
            var content = await host.FileTree.GetFileContentAsync("/" + path, CancellationToken.None);
            // Check the live tree, not a diff that could upload a copy while retaining inline bytes.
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
    public async Task Extraction_ReportsStoreFailuresAndReleasesWriter(bool failCommit)
    {
        var store = new TestContentStore(failCommit, failDispose: false);
        if (!failCommit)
            store.Writer.BeforeWrite = () => throw new IOException("write failed");
        var host = new BasicShellHost(TreeSource.Source(
            TreeSource.File("archive.zip", CreateArchive(("file", "content"u8.ToArray())))), StandardShellTools.Registry, store, ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        var command = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", "/archive.zip")));

        Assert.Equal(1, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains(failCommit ? "commit failed" : "write failed", host.StandardError.TextContent);
        Assert.Equal(1, Assert.Single(store.Writers).DisposeCount);
    }

    [Fact]
    public async Task Extraction_CancellationReleasesWriter()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new TestContentStore(failCommit: false, failDispose: false);
        store.Writer.BeforeWrite = () =>
        {
            // Cancel during streaming, after the initial inline buffer has spilled.
            if (store.Writer.BytesWritten > 1024 * 1024)
                cancellation.Cancel();
        };
        var host = new BasicShellHost(TreeSource.Source(
            TreeSource.File("archive.zip", CreateArchive(("file", new byte[2 * 1024 * 1024])))), StandardShellTools.Registry, store, ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        var command = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", "/archive.zip")));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => command.ExecuteAsync(host, cancellation.Token));
        Assert.Equal(1, Assert.Single(store.Writers).DisposeCount);
    }

    private static byte[] CreateArchive(params (string Path, byte[] Content)[] files)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in files)
            {
                using var output = archive.CreateEntry(path).Open();
                output.Write(content);
            }
        }
        return buffer.ToArray();
    }
}
