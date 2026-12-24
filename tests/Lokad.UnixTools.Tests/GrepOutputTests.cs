using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed class GrepOutputTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StopsBeforeTheNextBufferedMatchOrRead(bool appendFailed)
    {
        var host = Input("x\nx\n"u8.ToArray(), [2], false);
        host.EnqueueAppendResult(Stop(appendFailed));

        Assert.Equal(appendFailed ? 2 : 141, await Tool("x").ExecuteAsync(host, CancellationToken.None));

        AssertAppend(host, "x\n");
        Assert.Empty(host.ClosedDescriptors);
        using var remaining = await host.ReadAsync(FileDescriptor.StdIn, new(1, 16), CancellationToken.None);
        Assert.Equal("x\n"u8.ToArray(), remaining.Content.ToArray());
    }

    [Theory]
    [InlineData("-c", "1\n", false)]
    [InlineData("-c", "1\n", true)]
    [InlineData("-l", "(standard input)\n", false)]
    [InlineData("-l", "(standard input)\n", true)]
    [InlineData("-o", "x\n", false)]
    [InlineData("-o", "x\n", true)]
    public async Task FinalWritesRetainOutputOutcome(string option, string expected, bool appendFailed)
    {
        var host = Input("x\n"u8.ToArray(), [], true);
        host.EnqueueAppendResult(Stop(appendFailed));

        Assert.Equal(appendFailed ? 2 : 141, await Tool(option, "x").ExecuteAsync(host, CancellationToken.None));

        AssertAppend(host, expected);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HelpRetainsOutputOutcome(bool appendFailed)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueAppendResult(Stop(appendFailed));

        Assert.Equal(appendFailed ? 2 : 141, await Tool("--help").ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(FileDescriptor.StdOut, Assert.Single(host.Appends).Descriptor);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BinarySkipCountRetainsOutputOutcomeWithoutOpeningInput(bool appendFailed)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, default));
        host.EnqueueAppendResult(Stop(appendFailed));

        Assert.Equal(appendFailed ? 2 : 141, await Tool("-Ic", "x", "/input.png").ExecuteAsync(host, CancellationToken.None));

        AssertAppend(host, "0\n");
        Assert.Empty(host.ClosedDescriptors);
    }

    [Fact]
    public async Task StopsBeforeMatchWhenBeforeContextClosesOutput()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        var content = "a\nx\nx\n"u8.ToArray();
        host.EnqueueByteReadResult(content, ByteReadResult.Success(content.Length, reachedEoF: false));
        host.EnqueueAppendResult(DescriptorWriteResult.Closed);

        Assert.Equal(141, await Tool("-B1", "x").ExecuteAsync(host, CancellationToken.None));

        AssertAppend(host, "a\n");
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    public async Task BeforeContextReadErrorSurvivesClosureButNotOutputFailure(bool appendFailed, int expectedStatus)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        var content = "a\nx\nx\n"u8.ToArray();
        host.EnqueueByteReadResult(content, ByteReadResult.Failure(content.Length, error: new OperationError("read error\n"), reachedEoF: false));
        host.EnqueueAppendResult(Stop(appendFailed));
        if (!appendFailed)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(expectedStatus, await Tool("-B1", "x").ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("a\n"u8.ToArray(), host.Appends[0].Content);
        Assert.Equal(!appendFailed ? 2 : 1, host.Appends.Count);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StopsAfterContextGroupSeparator(bool appendFailed)
    {
        var host = Input("x\na\nb\nx\n"u8.ToArray(), [2, 4, 6], false);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(Stop(appendFailed));

        Assert.Equal(appendFailed ? 2 : 141, await Tool("-A1", "x").ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(["x\n", "a\n", "--\n"], host.Appends.Select(append => Utf8Text.Decode(append.Content)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyMatchingStopsAtItsExistingBatchBoundary(bool appendFailed)
    {
        var host = Input(Utf8Text.Encode(new string('x', 40_000)), [], true);
        host.EnqueueAppendResult(Stop(appendFailed));

        Assert.Equal(appendFailed ? 2 : 141, await Tool("-Fo", "x").ExecuteAsync(host, CancellationToken.None));

        var output = Assert.Single(host.Appends);
        Assert.Equal(FileDescriptor.StdOut, output.Descriptor);
        Assert.Equal(string.Concat(Enumerable.Repeat("x\n", 16_384)), Utf8Text.Decode(output.Content));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task OversizedOnlyMatchStopsBetweenPrefixContentAndTerminator(int stopAt)
    {
        var host = Input(Utf8Text.Encode(new string('x', 40_000) + "\nx\n"), [40_001], false);
        for (var index = 1; index < stopAt; index++)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Failure(new OperationError("Write failed\n")));

        Assert.Equal(2, await Tool("-Hon", "x.*").ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(stopAt, host.Appends.Count);
        Assert.Equal("(standard input):1:", Utf8Text.Decode(host.Appends[0].Content));
        if (stopAt >= 2)
            Assert.Equal(new string('x', 40_000), Utf8Text.Decode(host.Appends[1].Content));
        if (stopAt == 3)
            Assert.Equal("\n", Utf8Text.Decode(host.Appends[2].Content));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StopsBeforeOpeningLaterOperands(bool appendFailed)
    {
        var host = Input("x\nx\n"u8.ToArray(), [2], false);
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, default));
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueCloseDescriptor();
        host.EnqueueAppendResult(Stop(appendFailed));

        Assert.Equal(appendFailed ? 2 : 141, await Tool("x", "/one", "/later").ExecuteAsync(host, CancellationToken.None));

        AssertAppend(host, "/one:x\n");
        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StopsBeforeListingLaterRecursiveDirectories(bool appendFailed)
    {
        var host = Input("x\n"u8.ToArray(), [], false);
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Directory, default));
        host.EnqueueDirectoryEntries([new DirectoryEntry("nested", FilePathKind.Directory), new DirectoryEntry("later", FilePathKind.Directory)]);
        host.EnqueueDirectoryEntries([new DirectoryEntry("hit", FilePathKind.File)]);
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueCloseDescriptor();
        host.EnqueueAppendResult(Stop(appendFailed));

        Assert.Equal(appendFailed ? 2 : 141, await Tool("-r", "x", "/root").ExecuteAsync(host, CancellationToken.None));

        AssertAppend(host, "/root/nested/hit:x\n");
        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
    }

    [Fact]
    public async Task FailedOutputKeepsPriorityOverCloseFailure()
    {
        var host = Input("x\n"u8.ToArray(), [], true);
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, default));
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueCloseDescriptorTask(Task.FromException(new InvalidOperationException("close failed")));
        host.EnqueueAppendResult(DescriptorWriteResult.Failure(new OperationError("Write failed\n")));

        Assert.Equal(2, await Tool("x", "/input").ExecuteAsync(host, CancellationToken.None));

        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false, 2)]
    [InlineData(true, 2)]
    public async Task EarlierInputErrorSurvivesClosureButNotOutputFailure(bool appendFailed, int expectedStatus)
    {
        var host = Input("x\n"u8.ToArray(), [], true);
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Missing, default));
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, default));
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueCloseDescriptor();
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(Stop(appendFailed));

        Assert.Equal(expectedStatus, await Tool("x", "/missing", "/input").ExecuteAsync(host, CancellationToken.None));

        Assert.Equal([FileDescriptor.StdErr, FileDescriptor.StdOut], host.Appends.Select(append => append.Descriptor));
        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
    }

    [Fact]
    public async Task CanceledInputStillClosesItsOwnedDescriptor()
    {
        var host = new MockFileSystem();
        host.AddFile("/input", "x\n");
        using var cancellation = new CancellationTokenSource();
        host.BeforeRead = cancellation.Cancel;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Tool("x", "/input").ExecuteAsync(host, cancellation.Token));

        Assert.Equal(0, host.OpenFileCount);
    }

    private static TestOperationVisitor Input(ReadOnlyMemory<byte> content, int[] lineStarts, bool reachedEof)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueReadResult(ReadResult.Success(content, lineStarts, reachedEof));
        return host;
    }

    private static Grep Tool(params string[] args) =>
        Assert.IsType<Grep>(SearchTestTools.ParseGrep(new CommandInvocation("grep", args.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], null, null, null)));

    private static DescriptorWriteResult Stop(bool appendFailed) =>
        !appendFailed ? DescriptorWriteResult.Closed : DescriptorWriteResult.Failure(new OperationError("Write failed\n"));

    private static void AssertAppend(TestOperationVisitor host, string expected)
    {
        var output = Assert.Single(host.Appends);
        Assert.Equal(FileDescriptor.StdOut, output.Descriptor);
        Assert.Equal(expected, Utf8Text.Decode(output.Content));
    }
}
