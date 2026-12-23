using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class FindReportTests
{
    [Theory]
    [InlineData("-false -fprint out", "", "")]
    [InlineData("-false -fls out", "", "")]
    [InlineData("-fprint0 out", "a\0b\0", "")]
    [InlineData("-fprint out -quit", "a\n", "")]
    [InlineData("-fprint out -fprintf ./out %s,%p\\n", "a\n1,a\nb\n2,b\n", "")]
    [InlineData("-fprintf out %f -print", "ab", "a\nb\n")]
    [InlineData("-fprintf out %p -fprintf out X", "aXbX", "")]
    public async Task NamedReportsTruncateOnceAndPreserveActionOrder(string expression, string expected, string stdout)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "1");
        host.AddFile("/b", "22");
        host.AddFile("/out", "sentinel");
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", ["a", "b", .. expression.Split(' ')])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.ReadFile("/out"));
        Assert.Equal(stdout, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task ListingReportsShareFormattingAndDestination()
    {
        var host = new MockFileSystem();
        host.AddFile("/a b", "data");
        host.AddFile("/out", "sentinel");
        var tool = UnixToolRegistry.All.Factories["find"](
            BuildInvocation("find", "a b", "-ls", "-fls", "out", "-fls", "./out"));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        var listing = host.GetOutput(FileDescriptor.StdOut);
        Assert.NotEmpty(listing);
        Assert.Equal(listing + listing, host.ReadFile("/out"));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task ListingReportPropagatesCloseFailureWithoutMatches()
    {
        var host = new MockFileSystem { AfterDescriptorClose = _ => new OperationError("close failed\n") };
        host.AddFile("/a", "data");
        var tool = UnixToolRegistry.All.Factories["find"](BuildInvocation("find", "a", "-false", "-fls", "report"));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("close failed", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task OpeningStopsAtFirstFailureAndSkipsTraversal()
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "keep");
        host.AddFile("/early", "gone");
        host.AddFile("/late", "stay");
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find",
            "a", "-delete", "-fprint", "early", "-fprint", "a/b", "-fprint", "late")));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.ReadFile("/early"));
        Assert.Equal("stay", host.ReadFile("/late"));
        Assert.Equal("keep", host.ReadFile("/a"));
        Assert.Contains("a/b", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task CancellationDuringReportWriteRetiresBothHandlesEvenIfCloseThrows()
    {
        var host = new TestOperationVisitor([]);
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueOpenFileDescriptor(4);
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueueAppendTask(Task.FromCanceled<DescriptorWriteResult>(new CancellationToken(true)));
        host.EnqueueCloseDescriptorTask(Task.FromException(new IOException("late close")));
        host.EnqueueCloseDescriptor();
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find",
            "a", "-fprint", "one", "-fprint", "two")));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal([new FileDescriptor(3), new FileDescriptor(4)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(true, "find: report: write failed\n")]
    [InlineData(false, "find: report: close failed\n")]
    public async Task RetainsFirstFailureAndClosesEveryReportOnce(bool writeError, string expected)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueOpenFileDescriptor(4);
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueueAppendResult(writeError ? DescriptorWriteResult.Failure(new OperationError("write failed\n"))
            : DescriptorWriteResult.Open);
        if (!writeError)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueCloseDescriptorResult(new OperationError("close failed\n"));
        host.EnqueueCloseDescriptor();
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find",
            "a", "-fprint", "report", "-fprint", "second", "-quit")));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal([new FileDescriptor(3), new FileDescriptor(4)], host.ClosedDescriptors);
        Assert.Equal(FileDescriptor.StdErr, host.Appends[^1].Descriptor);
        Assert.Equal(expected, System.Text.Encoding.UTF8.GetString(host.Appends[^1].Content));
        Assert.Equal(writeError ? 2 : 3, host.Appends.Count);
    }
}
