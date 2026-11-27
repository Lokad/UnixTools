using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Memory;
using B = Lokad.Bash;
using BF = Lokad.Bash.Files;
using BashMemoryBudgetExceededException = Lokad.Bash.Memory.MemoryBudgetExceededException;
using BashPipeDescriptors = Lokad.Bash.Files.PipeDescriptors;

namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class BashHostAdapterTests
{
    [Fact]
    public async Task Pipe_write_reports_host_budget_refusal_to_Bash()
    {
        var memory = new MemoryGovernor(TestMemoryBudget.DefaultBytes);
        await using var host = new BasicShellHost(TreeSource.Empty(), StandardShellTools.Registry,
            new MemoryStore(), ShellCaptureLimits.Standard, memory);
        var adapter = host.ForBash();
        var pipe = Assert.IsType<BashPipeDescriptors>((await adapter.CreatePipeAsync(
            CancellationToken.None, CancellationToken.None)).Descriptors);
        using var reservation = memory.Reserve(memory.LimitBytes - memory.ReservedBytes);

        await Assert.ThrowsAsync<BashMemoryBudgetExceededException>(() =>
            adapter.WriteAsync(pipe.Write, new byte[] { 1 }, CancellationToken.None).AsTask());
    }

    [Fact]
    public async Task Metadata_failure_preserves_a_captured_snapshot()
    {
        var files = new MockFileSystem();
        files.AddFile("/input", "payload");
        var path = new FilePathLookup(new ShellPath("/input"), FileLinkFollowing.Follow);
        var capture = await files.ResolveFileAsync(path, CancellationToken.None);
        var error = new OperationError("exact size unavailable\n") { Kind = OperationErrorKind.PermissionDenied };
        var host = new TestOperationVisitor([])
        {
            FileHost = files,
            PathResolutions = [FilePathResolutionResult.Failure(error) with { File = capture.File }]
        };
        var adapter = host.ForBash();
        var bashPath = new BF.FilePathLookup(new B.ShellPath("/input"), BF.FileLinkFollowing.Follow);

        var result = Assert.Single(await adapter.ResolvePathsAsync([bashPath], BF.FilePathInfoRequest.MetadataWithExactSize,
            B.FileSnapshotRequest.Capture, CancellationToken.None));

        Assert.Equal(B.OperationErrorKind.PermissionDenied, result.Error?.Kind);
        var snapshot = Assert.IsAssignableFrom<B.FileSnapshot>(result.File?.Snapshot);
        var opened = await adapter.OpenReadAsync(snapshot, B.FileReadOpenMode.Deferred, CancellationToken.None);
        var descriptor = Assert.IsType<B.FileDescriptor>(opened.FileDescriptor);
        try
        {
            using var buffer = await adapter.ReadAsync(descriptor, BF.DescriptorReadRequest.UpTo(7), CancellationToken.None);
            Assert.Equal("payload"u8.ToArray(), buffer.Content.ToArray());
        }
        finally
        {
            Assert.Null(await adapter.CloseDescriptorAsync(descriptor));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Native_reads_invalidate_Bash_lookahead(bool resumeWhileBorrowed)
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var token = cancellation.Token;
        await using var host = new BasicShellHost(TreeSource.Empty(), StandardShellTools.Registry,
            new MemoryStore(), ShellCaptureLimits.Standard, new MemoryGovernor(TestMemoryBudget.DefaultBytes));
        var adapter = host.ForBash();
        var pipe = Assert.IsType<PipeDescriptors>((await host.CreatePipeAsync(token, token)).Descriptors);
        Assert.True((await host.WriteAsync(pipe.Write, "abcd"u8.ToArray(), token)).CanAcceptMore);
        var descriptor = new B.FileDescriptor(pipe.Read.Id);
        var first = await adapter.ReadAsync(descriptor, BF.DescriptorReadRequest.UpTo(4), token);
        var continuation = new BF.DescriptorReadRequest(4, 4, first.Position);
        first.Dispose();

        using var nativeRead = await host.ReadAsync(pipe.Read, DescriptorReadRequest.UpTo(4), token);
        nativeRead.Consume(3);
        var pending = resumeWhileBorrowed ? adapter.ReadAsync(descriptor, continuation, token) : default;
        nativeRead.Dispose();
        using var resumed = await (resumeWhileBorrowed ? pending : adapter.ReadAsync(descriptor, continuation, token));

        Assert.Equal("d"u8.ToArray(), resumed.Content.ToArray());
    }
}
