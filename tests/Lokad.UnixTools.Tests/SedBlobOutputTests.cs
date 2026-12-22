using Lokad.UnixTools.Hosting.Commands;
using Lokad.ContentAddr;
using Lokad.ContentAddr.Memory;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Tests.EndToEnd;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed class SedBlobOutputTests
{
    [Theory]
    [InlineData("out", "A1234\nB\n", "A1234\nB\n")]
    [InlineData("./out", "A1234\nB\n", "A1234\n")]
    [InlineData("d/../out", "A1234\nB\n", "A1234\n")]
    [InlineData("./out", "A\nB1234\n", "A\n234\n")]
    [InlineData("d/../out", "A\nB1234\n", "A\n234\n")]
    public async Task ScriptOutputsKeepIndependentOffsetsBySpelling(string other, string input, string expected)
    {
        // A mock which publishes whole files on close cannot exercise overlapping offsets.
        await using var host = new BasicShellHost(
            TreeSource.Source(TreeSource.Directory("d"), TreeSource.File("input", input)),
            StandardShellTools.Registry, new MemoryStore(), ShellCaptureLimits.Standard,
            new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        var tool = Tool("-n", "-e", "1w out", "-e", "2W " + other, "input");

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(expected), await EndToEndHarness.ReadFileBytesAsync(host, "/out"));
        Assert.Empty(host.StandardError.TextContent);
    }

    [Fact]
    public async Task InPlace_PublishesCompletedEditsAsBlobsWithoutReuploadingBackups()
    {
        var inputs = new MemoryStore();
        var small = await inputs.WriteAsync(Content(16 * 1024), CancellationToken.None);
        var empty = await inputs.WriteAsync(ReadOnlyMemory<byte>.Empty, CancellationToken.None);
        var large = await inputs.WriteAsync(Content(2 * 1024 * 1024 + 7), CancellationToken.None);
        WrittenBlob[] files = [.. Enumerable.Repeat(small, 32), empty, large];
        var source = TreeSource.Source(files.Select((file, index) =>
            TreeSource.BlobFile($"file{index}", file.Size, inputs[file.Hash])).ToArray());
        var store = new TestContentStore(failCommit: false, failDispose: false);
        var host = new BasicShellHost(source, StandardShellTools.Registry, store, ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));

        Assert.Equal(0, await Tool(["-i.bak", "s/x/y/", .. Enumerable.Range(0, files.Length).Select(i => $"/file{i}")])
            .ExecuteAsync(host, CancellationToken.None));

        Assert.Empty(host.StandardError.TextContent);
        Assert.Equal(files.Length, store.Writers.Count);
        for (var index = 0; index < files.Length; index++)
        {
            var expected = Content((int)files[index].Size);
            for (var offset = 0; offset < expected.Length; offset += 80)
                expected[offset] = (byte)'y';

            var content = await host.FileTree.GetFileContentAsync($"/file{index}", CancellationToken.None);
            Assert.Equal(FileContentSourceKind.Blob, content.Kind);
            Assert.False(content.HasInlineContent);
            using var input = await Assert.IsAssignableFrom<IReadBlobRef>(content.Blob).OpenAsync(CancellationToken.None);
            using var output = new MemoryStream();
            await input.CopyToAsync(output);
            Assert.Equal(expected, output.ToArray());

            var backup = await host.FileTree.GetFileContentAsync($"/file{index}.bak", CancellationToken.None);
            Assert.Equal(files[index].Hash, Assert.IsAssignableFrom<IReadBlobRef>(backup.Blob).Hash);
            Assert.Equal(FileContentSourceKind.None,
                (await host.FileTree.GetFileContentAsync($"/file{index}.sed-tmp", CancellationToken.None)).Kind);

            var writer = store.Writers[index];
            Assert.Equal(1, writer.CommitCount);
            Assert.Equal(1, writer.DisposeCount);
            Assert.Equal(expected.Length, writer.BytesWritten);
            if (expected.Length <= 1024 * 1024)
                Assert.Equal(expected.Length == 0 ? 0 : 1, writer.WriteCount);
            else
                Assert.InRange(writer.WriteCount, 1, 100); // Batched writes, despite thousands of short lines.
        }

        static byte[] Content(int length)
        {
            var bytes = new byte[length];
            Array.Fill(bytes, (byte)'x');
            for (var offset = 79; offset < length; offset += 80)
                bytes[offset] = (byte)'\n';
            return bytes;
        }
    }

    [Theory]
    [InlineData("", "", 1)]
    [InlineData("before\n", "\nafter\n", 3)]
    public async Task InPlace_LongLinesKeepDirectStoreWrites(string prefix, string suffix, int expectedWrites)
    {
        var line = new string('x', 2 * 1024 * 1024);
        var original = prefix + line + suffix;
        var store = new TestContentStore(failCommit: false, failDispose: false);
        var host = new BasicShellHost(TreeSource.Source(TreeSource.File("file", original)), StandardShellTools.Registry, store, ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));

        Assert.Equal(0, await Tool("-i", "s/x/y/", "/file").ExecuteAsync(host, CancellationToken.None));

        Assert.Empty(host.StandardError.TextContent);
        Assert.Equal(prefix + "y" + line[1..] + suffix, await EndToEndHarness.ReadFileAsync(host, "/file"));
        Assert.Equal(FileContentSourceKind.Blob,
            (await host.FileTree.GetFileContentAsync("/file", CancellationToken.None)).Kind);
        var writer = Assert.Single(store.Writers);
        Assert.Equal(expectedWrites, writer.WriteCount);
        Assert.Equal(original.Length, writer.BytesWritten);
        Assert.Equal(1, writer.CommitCount);
        Assert.Equal(1, writer.DisposeCount);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task InPlace_StorageFailurePreservesOriginalAndBackup(bool failCommit, bool failDispose)
    {
        var store = new TestContentStore(failCommit, failDispose);
        var writeFailure = new IOException("write failed");
        if (!failCommit && !failDispose)
            store.Writer.BeforeWrite = () => throw writeFailure;
        var host = new BasicShellHost(TreeSource.Source(
            TreeSource.File("file", "x\n"), TreeSource.File("file.bak", "previous backup\n")), StandardShellTools.Registry, store, ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));

        Assert.Equal(1, await Tool("-i.bak", "s/x/y/", "/file").ExecuteAsync(host, CancellationToken.None));
        var failure = failCommit ? store.Writer.CommitFailure : failDispose ? store.Writer.DisposeFailure : writeFailure;
        Assert.Equal($"sed: /file.sed-tmp: {failure.Message}\n", host.StandardError.TextContent);
        Assert.Equal(1, Assert.Single(store.Writers).DisposeCount);
        await AssertPreservedAsync(host, "x\n");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InPlace_InputCloseFailurePreservesOriginalEvenAfterEarlierError(bool earlierError)
    {
        var stream = new TestContentReadStream(throwOnDispose: true);
        stream.Write("x\n"u8);
        stream.Position = 0;
        var blob = new StreamBlobRef(_ => Task.FromResult<Stream>(stream), 2, default, _ => Task.FromResult<IReadOnlyList<Hash>>([]));
        var host = new BasicShellHost(TreeSource.Source(
            TreeSource.BlobFile("file", 2, blob), TreeSource.File("file.bak", "previous backup\n")),
            StandardShellTools.Registry, new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        var original = await host.FileTree.GetFileContentAsync("/file", CancellationToken.None);
        var tool = Tool(earlierError
            ? ["-i.bak", "s/x/y/", "/missing", "/file"]
            : ["-i.bak", "s/x/y/", "/file"]);

        Assert.Equal(earlierError ? 2 : 1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(original, await host.FileTree.GetFileContentAsync("/file", CancellationToken.None));
        Assert.Equal("previous backup\n", await EndToEndHarness.ReadFileAsync(host, "/file.bak"));
        Assert.Equal(FileContentSourceKind.None,
            (await host.FileTree.GetFileContentAsync("/file.sed-tmp", CancellationToken.None)).Kind);
        Assert.Equal(1, stream.DisposeCount);
        Assert.Equal(new FileDescriptor[] { 0, 1, 2 },
            host.RegisteredDescriptors.OrderBy(descriptor => descriptor.Id));
        Assert.Contains(earlierError ? "/missing" : "sed: /file: close failed\n", host.StandardError.TextContent);
    }

    [Fact]
    public async Task InPlace_CancellationCleansUpAndPreservesOriginalAndBackup()
    {
        using var cancellation = new CancellationTokenSource();
        var store = new TestContentStore(failCommit: false, failDispose: true);
        store.Writer.BeforeWrite = () =>
        {
            // Cancel after the initial buffer has spilled and streaming has begun.
            if (store.Writer.BytesWritten > 1024 * 1024)
                cancellation.Cancel();
        };
        var original = string.Concat(Enumerable.Repeat(new string('x', 4095) + "\n", 512));
        var host = new BasicShellHost(TreeSource.Source(
            TreeSource.File("file", original), TreeSource.File("file.bak", "previous backup\n")), StandardShellTools.Registry, store, ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Tool("-i.bak", "s/x/y/", "/file").ExecuteAsync(host, cancellation.Token));

        Assert.Equal(1, Assert.Single(store.Writers).DisposeCount);
        await AssertPreservedAsync(host, original);
    }

    [Fact]
    public async Task InPlace_WithMemoryStoreReplacesFileAndKeepsBackup()
    {
        var host = new BasicShellHost(TreeSource.Source(
            TreeSource.File("file", "x\n"), TreeSource.File("file.bak", "previous backup\n")), StandardShellTools.Registry, store: new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));

        Assert.Equal(0, await Tool("-i.bak", "s/x/y/", "/file").ExecuteAsync(host, CancellationToken.None));

        Assert.Empty(host.StandardError.TextContent);
        Assert.Equal("y\n", await EndToEndHarness.ReadFileAsync(host, "/file"));
        Assert.Equal("x\n", await EndToEndHarness.ReadFileAsync(host, "/file.bak"));
        Assert.Equal(FileContentSourceKind.Blob,
            (await host.FileTree.GetFileContentAsync("/file", CancellationToken.None)).Kind);
        Assert.Equal(FileContentSourceKind.None,
            (await host.FileTree.GetFileContentAsync("/file.sed-tmp", CancellationToken.None)).Kind);
    }

    private static async Task AssertPreservedAsync(BasicShellHost host, string original)
    {
        Assert.Equal(original, await EndToEndHarness.ReadFileAsync(host, "/file"));
        Assert.Equal("previous backup\n", await EndToEndHarness.ReadFileAsync(host, "/file.bak"));
        Assert.Equal(FileContentSourceKind.None,
            (await host.FileTree.GetFileContentAsync("/file.sed-tmp", CancellationToken.None)).Kind);
        Assert.Equal(new FileDescriptor[] { 0, 1, 2 },
            host.RegisteredDescriptors.OrderBy(descriptor => descriptor.Id).ToArray());
    }

    private static Sed Tool(params string[] args) =>
        Assert.IsType<Sed>(SedTestTool.TryParse(new CommandInvocation("sed", args.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));
}
