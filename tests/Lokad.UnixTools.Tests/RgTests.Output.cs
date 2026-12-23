using System.Text;
using Lokad.ContentAddr;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools.Rg;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    public enum OutputInputKind { Inline, SmallBlob, LargeBlob }

    [Theory]
    [InlineData(OutputInputKind.Inline, "2:hit hit\n", "-n", "hit")]
    [InlineData(OutputInputKind.LargeBlob, "2:hit hit\n", "-n", "hit")]
    [InlineData(OutputInputKind.Inline, "2:hit\n2:hit\n", "-no", "hit")]
    [InlineData(OutputInputKind.LargeBlob, "2:hit\n2:hit\n", "-no", "hit")]
    [InlineData(OutputInputKind.Inline, "1-before\n2:hit hit\n3-after\n", "-n", "-C", "1", "hit")]
    [InlineData(OutputInputKind.LargeBlob, "1-before\n2:hit hit\n3-after\n", "-n", "-C", "1", "hit")]
    [InlineData(OutputInputKind.Inline, "1\n", "-nc", "hit")]
    [InlineData(OutputInputKind.LargeBlob, "1\n", "-nc", "hit")]
    [InlineData(OutputInputKind.Inline, "2\n", "-co", "hit")]
    [InlineData(OutputInputKind.LargeBlob, "2\n", "-co", "hit")]
    [InlineData(OutputInputKind.Inline, "2:hit hit\n3:after\n", "-nU", "hit\\nafter")]
    [InlineData(OutputInputKind.LargeBlob, "2:hit hit\n3:after\n", "-nU", "hit\\nafter")]
    [InlineData(OutputInputKind.Inline, "2:hit\n3:after\n", "-nUo", "hit\\nafter")]
    [InlineData(OutputInputKind.LargeBlob, "2:hit\n3:after\n", "-nUo", "hit\\nafter")]
    [InlineData(OutputInputKind.Inline, "1\n", "-Uc", "hit\\nafter")]
    [InlineData(OutputInputKind.LargeBlob, "1\n", "-Uc", "hit\\nafter")]
    public async Task Rg_NoFilenameSuppressesPrefixesAcrossOutputModes(OutputInputKind kind, string expected, params string[] args)
    {
        await using var fileSystem = await OutputInputAsync(kind, "before\nhit hit\nafter\nlast\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", ["-I", .. args, "/input"])));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Equal(expected, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rg_StandardInputStopsReadingAfterTerminalOutput(bool appendFailed)
    {
        await using var fileSystem = new RgTestHost();
        var host = OutputHost(fileSystem.Host, appendFailed);
        host.EnqueueReadResult(ReadResult.Success("hit\n"u8.ToArray(), [], reachedEoF: false));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "hit", "-")));

        Assert.Equal(appendFailed ? 2 : 0, await tool.ExecuteAsync(host, CancellationToken.None));

        AssertOutput(host, "hit\n");
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(OutputInputKind.Inline, false)]
    [InlineData(OutputInputKind.Inline, true)]
    [InlineData(OutputInputKind.SmallBlob, false)]
    [InlineData(OutputInputKind.SmallBlob, true)]
    [InlineData(OutputInputKind.LargeBlob, false)]
    [InlineData(OutputInputKind.LargeBlob, true)]
    public async Task Rg_StopsAfterTerminalOutput(OutputInputKind kind, bool appendFailed)
    {
        await using var fileSystem = await OutputInputAsync(kind, "x\nx\n");
        var host = OutputHost(fileSystem.Host, appendFailed);
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, default));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "x", "/input")));

        Assert.Equal(appendFailed ? 2 : 0, await tool.ExecuteAsync(host, CancellationToken.None));

        AssertOutput(host, "x\n");
    }

    [Theory]
    [InlineData(OutputInputKind.Inline, "-o", "x\n")]
    [InlineData(OutputInputKind.LargeBlob, "-o", "x\n")]
    [InlineData(OutputInputKind.Inline, "-c", "2\n")]
    [InlineData(OutputInputKind.LargeBlob, "-c", "2\n")]
    [InlineData(OutputInputKind.Inline, "-U", "xx\n")]
    [InlineData(OutputInputKind.LargeBlob, "-U", "xx\n")]
    [InlineData(OutputInputKind.Inline, "-l", "/input\n")]
    [InlineData(OutputInputKind.LargeBlob, "-l", "/input\n")]
    [InlineData(OutputInputKind.Inline, "-C", "before\n")]
    [InlineData(OutputInputKind.LargeBlob, "-C", "before\n")]
    [InlineData(OutputInputKind.Inline, "--json-flat", "{\"type\":\"match\",\"path\":\"/input\",\"line_number\":2,\"line\":\"xx\\n\"}\n")]
    [InlineData(OutputInputKind.LargeBlob, "--json-flat", "{\"type\":\"match\",\"path\":\"/input\",\"line_number\":2,\"line\":\"xx\\n\"}\n")]
    public async Task Rg_OutputModesRetainFailure(OutputInputKind kind, string option, string expected)
    {
        await using var fileSystem = await OutputInputAsync(kind, "before\nxx\nafter\nx\n");
        var host = OutputHost(fileSystem.Host, appendFailed: true);
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, default));
        string[] args = option == "-C" ? [option, "1", "x", "/input"] : [option, "x", "/input"];
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", args)));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));

        AssertOutput(host, expected);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Rg_FileListingStopsAtTerminalOutput(bool nul, bool appendFailed)
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/first", "x\n");
        await fileSystem.AddFileAsync("/later", "x\n");
        var host = OutputHost(fileSystem.Host, appendFailed);
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, default));
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, default));
        string[] args = nul ? ["--files", "-0", "/first", "/later"] : ["--files", "/first", "/later"];
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", args)));

        Assert.Equal(appendFailed ? 2 : 0, await tool.ExecuteAsync(host, CancellationToken.None));

        AssertOutput(host, nul ? "/first\0" : "/first\n");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rg_OnlyMatchingStopsBeforeMoreLargeFileWork(bool appendFailed)
    {
        var store = new MemoryStore();
        var content = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("x\n", 300)));
        var blob = store[(await store.WriteAsync(content, CancellationToken.None)).Hash];
        var stream = new OutputSearchStream(content, failOnClose: false);
        var active = new ObservedBlob(blob, delayOpen: false) { ContentStream = stream };
        var later = new ObservedBlob(blob, delayOpen: false);
        var speculative = new ObservedBlob(blob, delayOpen: true);
        await using var fileSystem = new RgTestHost(TreeSource.Source(
            TreeSource.BlobFile("active", 1024 * 1024, active),
            TreeSource.BlobFile("later", 1024 * 1024, later),
            TreeSource.BlobFile("small", content.Length, speculative)));
        var host = OutputHost(fileSystem.Host, appendFailed);
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, default));
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, default));
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, default));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-o", "x", "/active", "/later", "/small")));

        Assert.Equal(appendFailed ? 2 : 0, await tool.ExecuteAsync(host, CancellationToken.None));

        AssertOutput(host, "/active:x\n");
        Assert.Equal(1, stream.ReadCount);
        Assert.Equal(1, stream.CloseCount);
        Assert.Equal(0, later.OpenCount);
        Assert.Equal(1, speculative.CancelledOpenCount);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Rg_OutputStopDoesNotRefillSmallPrefetch(bool delayOpen, bool appendFailed)
    {
        var store = new MemoryStore();
        var blob = new ObservedBlob(store[(await store.WriteAsync("x\nx\n"u8.ToArray(), CancellationToken.None)).Hash], delayOpen);
        var source = TreeSource.Source(Enumerable.Range(0, 20)
            .Select(index => TreeSource.BlobFile($"{index}.txt", 4, blob)).ToArray());
        await using var fileSystem = new RgTestHost(source);
        await fileSystem.AddFileAsync("/!inline", "x\nx\n");
        var host = OutputHost(fileSystem.Host, appendFailed);
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Directory, default));
        host.EnqueueDirectoryEntries((await fileSystem.Host.ListDirectoryAsync(new FilePathLookup(ShellPath.Root, FileLinkFollowing.Follow),
            DirectoryMetadataRequest.None, DirectorySnapshotRequest.CaptureAvailable,
            DirectoryAccessPattern.SingleDirectory, CancellationToken.None)).Entries.OrderBy(entry => entry.Name, StringComparer.Ordinal).ToArray());
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "x", "/")));

        Assert.Equal(appendFailed ? 2 : 0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Single(host.Appends);
        Assert.Equal(4, blob.OpenCount);
        Assert.Equal(delayOpen ? 4 : 0, blob.CancelledOpenCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rg_OutputStopAvoidsOpeningLaterLargeFile(bool appendFailed)
    {
        var store = new MemoryStore();
        var content = store[(await store.WriteAsync("x\nx\n"u8.ToArray(), CancellationToken.None)).Hash];
        var pending = new ObservedBlob(content, delayOpen: true);
        await using var fileSystem = new RgTestHost(TreeSource.Source(
            TreeSource.BlobFile("large", 1024 * 1024, pending),
            TreeSource.BlobFile("small", 4, content)));
        var host = OutputHost(fileSystem.Host, appendFailed);
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, default));
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, default));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "x", "/small", "/large")));

        Assert.Equal(appendFailed ? 2 : 0, await tool.ExecuteAsync(host, CancellationToken.None));

        AssertOutput(host, "/small:x\n");
        Assert.Equal(0, pending.OpenCount);
        Assert.Equal(0, pending.CancelledOpenCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rg_OutputFailureWinsOverOwnedCloseFailure(bool appendFailed)
    {
        var store = new MemoryStore();
        var content = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("x\n", 300)));
        var stream = new OutputSearchStream(content, failOnClose: true);
        var blob = new ObservedBlob(store[(await store.WriteAsync(content, CancellationToken.None)).Hash], delayOpen: false)
        {
            ContentStream = stream
        };
        await using var fileSystem = new RgTestHost(TreeSource.Source(TreeSource.BlobFile("input", 1024 * 1024, blob)));
        var host = OutputHost(fileSystem.Host, appendFailed);
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, default));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-o", "x", "/input")));

        if (!appendFailed)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("x\n", Utf8Text.Decode(host.Appends[0].Content));
        if (!appendFailed)
            Assert.Equal("rg: /input: close failed\n", Utf8Text.Decode(host.Appends[1].Content));
        Assert.Equal(1, stream.CloseCount);
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    public async Task Rg_PathErrorSurvivesClosureButNotOutputFailure(bool appendFailed, int expected)
    {
        await using var fileSystem = await OutputInputAsync(OutputInputKind.Inline, "x\n");
        var host = new TestOperationVisitor([]) { RecordAppends = true, FileHost = fileSystem.Host };
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Missing, default));
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, default));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(!appendFailed ? DescriptorWriteResult.Closed : DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "x", "/missing", "/input")));

        Assert.Equal(expected, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal([FileDescriptor.StdErr, FileDescriptor.StdOut], host.Appends.Select(append => append.Descriptor));
    }

    [Theory]
    [InlineData(false, false, 2)]
    [InlineData(false, true, 2)]
    [InlineData(true, false, 2)]
    [InlineData(true, true, 2)]
    public async Task Rg_OpenErrorSurvivesClosureButNotOutputFailure(bool large, bool appendFailed, int expected)
    {
        var store = new MemoryStore();
        var content = store[(await store.WriteAsync("x\n"u8.ToArray(), CancellationToken.None)).Hash];
        var bad = new ObservedBlob(content, delayOpen: false) { OpenFailure = new IOException("unavailable") };
        var size = large ? 1024 * 1024 : 2;
        await using var fileSystem = new RgTestHost(TreeSource.Source(
            TreeSource.BlobFile("bad", size, bad),
            TreeSource.BlobFile("input", size, content)));
        var host = new TestOperationVisitor([]) { RecordAppends = true, FileHost = fileSystem.Host };
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, default));
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, default));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(!appendFailed ? DescriptorWriteResult.Closed : DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "x", "/bad", "/input")));

        Assert.Equal(expected, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal([FileDescriptor.StdErr, FileDescriptor.StdOut], host.Appends.Select(append => append.Descriptor));
        Assert.Equal("rg: /bad: unavailable\n", Utf8Text.Decode(host.Appends[0].Content));
        Assert.Equal("/input:x\n", Utf8Text.Decode(host.Appends[1].Content));
    }

    [Fact]
    public async Task FileListingPublishesDiscoveredNamesBeforeTheNextOperand()
    {
        var host = OutputHost(new MockFileSystem(), appendFailed: true);
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Directory, default));
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, default));
        host.EnqueueDirectoryEntries([new DirectoryEntry("one", FilePathKind.File), new DirectoryEntry("two", FilePathKind.File)]);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--files", "-0", "/dir", "/later")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        AssertOutput(host, "/dir/one\0/dir/two\0");
    }

    private static TestOperationVisitor OutputHost(IShellHost fileHost, bool appendFailed)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true, FileHost = fileHost };
        host.EnqueueAppendResult(!appendFailed ? DescriptorWriteResult.Closed : DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        return host;
    }

    private static void AssertOutput(TestOperationVisitor host, string expected)
    {
        var output = Assert.Single(host.Appends);
        Assert.Equal(FileDescriptor.StdOut, output.Descriptor);
        Assert.Equal(expected, Utf8Text.Decode(output.Content));
    }

    private static async Task<RgTestHost> OutputInputAsync(OutputInputKind kind, string text)
    {
        if (kind == OutputInputKind.Inline)
        {
            return new RgTestHost(TreeSource.Source(TreeSource.File("input", Encoding.UTF8.GetBytes(text))));
        }

        var store = new MemoryStore();
        var content = Encoding.UTF8.GetBytes(text);
        var blob = store[(await store.WriteAsync(content, CancellationToken.None)).Hash];
        return new RgTestHost(TreeSource.Source(TreeSource.BlobFile("input", kind == OutputInputKind.LargeBlob ? 1024 * 1024 : content.Length, blob)));
    }

}
