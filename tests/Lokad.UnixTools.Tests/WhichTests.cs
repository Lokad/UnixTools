using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class WhichTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_ReportsLookupFailureAndContinuesOtherOperands(bool outputClosed)
    {
        var tool = Assert.IsType<Which>(Which.TryParse(new CommandInvocation(
            "which", [ShellValue.FromText("first"), ShellValue.FromText("denied"), ShellValue.FromText("missing"), ShellValue.FromText("last")],
            ShellPath.Root, [], null, null, new FileDescriptor(9))));
        var host = new TestOperationVisitor([])
        {
            RecordAppends = true,
            CommandLookupResults = [new CommandLookupResult.Found("/first"),
                new CommandLookupResult.Failed(new OperationError("provider detail \r\n\n")),
                new CommandLookupResult.Missing(), new CommandLookupResult.Found("/last")]
        };
        host.EnqueueAppendResult(outputClosed ? DescriptorWriteResult.Closed : DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.WriteFailure);
        if (!outputClosed)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(outputClosed ? 2 : 3, host.Appends.Count);
        Assert.Equal(new FileDescriptor(9), host.Appends[1].Descriptor);
        Assert.Equal("which: denied: provider detail \r\n\n"u8.ToArray(), host.Appends[1].Content);
        if (!outputClosed)
            Assert.Equal("/last\n"u8.ToArray(), host.Appends[2].Content);
    }

    [Fact]
    public async Task ExecuteAsync_MergedOutputClosurePreservesPendingLookupFailure()
    {
        var tool = Assert.IsType<Which>(Which.TryParse(new CommandInvocation(
            "which", [ShellValue.FromText("first"), ShellValue.FromText("denied")], ShellPath.Root, [], null, null, FileDescriptor.StdOut)));
        var host = new TestOperationVisitor([])
        {
            RecordAppends = true,
            CommandLookupResults = [new CommandLookupResult.Found("/first"),
                new CommandLookupResult.Failed(new OperationError("denied\n"))]
        };
        host.EnqueueAppendResult(DescriptorWriteResult.Closed);

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Single(host.Appends);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_ClosedDiagnosticChannelOnlyStopsAliasedOutput(bool merged)
    {
        var tool = Assert.IsType<Which>(Which.TryParse(new CommandInvocation(
            "which", [ShellValue.FromText("denied"), ShellValue.FromText("unavailable"), ShellValue.FromText("last")],
            ShellPath.Root, [], null, null, merged ? FileDescriptor.StdOut : FileDescriptor.StdErr)));
        var host = new TestOperationVisitor([])
        {
            RecordAppends = true,
            CommandLookupResults = [new CommandLookupResult.Failed(new OperationError("denied\n")),
                new CommandLookupResult.Failed(new OperationError("unavailable\n")), new CommandLookupResult.Found("/last")]
        };
        host.EnqueueAppendResult(DescriptorWriteResult.Closed);
        if (!merged)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(merged ? 1 : 2, host.Appends.Count);
        Assert.Equal("which: denied: denied\n"u8.ToArray(), host.Appends[0].Content);
        if (!merged)
        {
            Assert.Equal(FileDescriptor.StdOut, host.Appends[1].Descriptor);
            Assert.Equal("/last\n"u8.ToArray(), host.Appends[1].Content);
        }
    }

    [Fact]
    public async Task ExecuteAsync_PreservesOutputFailureAndStopsWriting()
    {
        var tool = Assert.IsType<Which>(Which.TryParse(new CommandInvocation("which", [ShellValue.FromText("cat"), ShellValue.FromText("wc")], currentDirectory: ShellPath.Root, [], null, null, null)));
        var host = new TestOperationVisitor([])
        {
            CommandLookupResults = [new CommandLookupResult.Found("/usr/bin/cat"), new CommandLookupResult.Found("/usr/bin/wc")]
        };
        host.EnqueueAppendResult(DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        // A second append would exhaust the queue and fail the test.
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
    }

    [Fact]
    public async Task ExecuteAsync_PropagatesCancellation()
    {
        var tool = Assert.IsType<Which>(Which.TryParse(new CommandInvocation("which", [ShellValue.FromText("cat")], currentDirectory: ShellPath.Root, [], null, null, null)));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            tool.ExecuteAsync(new TestOperationVisitor([]), cancellation.Token));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task ExecuteAsync_RejectsMalformedHostResultCount(int resultCount)
    {
        var invocation = new CommandInvocation("which", [ShellValue.FromText("cat")], currentDirectory: ShellPath.Root, [], null, null, null);
        var tool = Assert.IsType<Which>(Which.TryParse(invocation));
        var results = Enumerable
            .Repeat<CommandLookupResult>(new CommandLookupResult.Missing(), resultCount)
            .ToArray();
        var host = new TestOperationVisitor([]) { CommandLookupResults = results };

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(
            $"Host returned {resultCount} command lookup results; expected 1.",
            exception.Message);
    }
}
