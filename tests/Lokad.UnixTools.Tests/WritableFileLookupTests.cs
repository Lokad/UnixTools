using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
namespace Lokad.UnixTools.Tests;

public sealed class WritableFileLookupTests
{
    [Theory]
    [InlineData("/link", FileLinkFollowing.NoFollow)]
    [InlineData("/dangling", FileLinkFollowing.NoFollow)]
    [InlineData("/link/", FileLinkFollowing.NoFollow)]
    [InlineData("/alias/../target", FileLinkFollowing.Follow)]
    public async Task WholeFileWritesForwardLookupAndLeaveInputUnreadOnFailure(string path, FileLinkFollowing following)
    {
        var inner = new TestOperationVisitor([]);
        var failure = new OperationError("open rejected\n");
        inner.EnqueueFileOpenResult(FileOpenResult.Failed(failure));
        inner.EnqueueFileOpenResult(FileOpenResult.Failed(failure));
        var host = new LoggingShellHost(inner);
        var lookup = new FilePathLookup(RawShellPath.Parse(path), ShellPath.Root, following);
        using var input = new MemoryStream("content"u8.ToArray());

        Assert.Equal(failure, await host.WriteFileAsync(lookup, input, FileCreationMode.CreateNew, CancellationToken.None));
        Assert.False(await host.WriteFileAsync(lookup, "content", CancellationToken.None));

        Assert.Equal(0, input.Position);
        Assert.True(input.CanRead);
        Assert.Equal(2, inner.WritableOpenRequests.Count);
        Assert.Equal(FileCreationMode.CreateNew, inner.WritableOpenRequests[0].CreationMode);
        Assert.Equal(FileWriteRetention.ReleaseOnClose, inner.WritableOpenRequests[0].Retention);
        Assert.Equal(FileWriteRetention.AllowInMemory, inner.WritableOpenRequests[1].Retention);
        Assert.All(inner.WritableOpenRequests, request => Assert.Equal(lookup, request.Path));
        Assert.Empty(inner.ClosedDescriptors);
        Assert.Empty(inner.PathInfoRequests);
    }

    [Theory]
    [InlineData(">", WritableFileOpenMode.WriteTruncate)]
    [InlineData(">>", WritableFileOpenMode.WriteAppend)]
    [InlineData("<>", WritableFileOpenMode.ReadWrite)]
    public async Task RedirectionsLeaveSymbolicTraversalToTheHost(string redirection, WritableFileOpenMode mode)
    {
        // A host may resolve this through a directory link to a different physical parent.
        var inner = new TestOperationVisitor([]) { RecordAppends = true };
        inner.EnqueueOpenFileDescriptor(3);
        inner.EnqueueCloseDescriptor();
        inner.EnqueueAppendResult(DescriptorWriteResult.Open);
        var host = new LoggingShellHost(inner);

        var result = await host.RunAsync($"printf new 1{redirection} /alias/../target", CancellationToken.None);

        Assert.Equal(0, result.ExitCode);
        var request = Assert.Single(inner.WritableOpenRequests);
        Assert.Equal(new FilePathLookup(RawShellPath.Parse("/alias/../target"), ShellPath.Root, FileLinkFollowing.Follow), request.Path);
        Assert.Equal(mode, request.Mode);
        Assert.Equal(FileCreationMode.OpenOrCreate, request.CreationMode);
        Assert.Equal(new FileDescriptor(3), Assert.Single(inner.Appends).Descriptor);
        Assert.Equal(new FileDescriptor(3), Assert.Single(inner.ClosedDescriptors));
        Assert.Empty(inner.PathInfoRequests);
        Assert.Empty(inner.ResolutionBatches);
    }

    [Theory]
    [InlineData("/link", FileLinkFollowing.NoFollow)]
    [InlineData("/dangling", FileLinkFollowing.NoFollow)]
    [InlineData("/link/", FileLinkFollowing.NoFollow)]
    [InlineData("/alias/../target", FileLinkFollowing.Follow)]
    public async Task LoggingPreservesOpenPoliciesAndFailure(string path, FileLinkFollowing following)
    {
        var inner = new TestOperationVisitor([]);
        var failure = FileOpenResult.Failed(new OperationError("open rejected\n"));
        inner.EnqueueFileOpenResult(failure);
        var lookup = new FilePathLookup(RawShellPath.Parse(path), ShellPath.Root, following);
        var host = new LoggingShellHost(inner);

        var opened = await host.OpenWritableFileAsync(
            lookup, WritableFileOpenMode.WriteTruncate, FileCreationMode.CreateNew, FileWriteRetention.ReleaseOnClose, CancellationToken.None);

        Assert.Equal(failure, opened);
        Assert.Equal((lookup, WritableFileOpenMode.WriteTruncate, FileCreationMode.CreateNew, FileWriteRetention.ReleaseOnClose),
            Assert.Single(inner.WritableOpenRequests));
        Assert.Empty(inner.ClosedDescriptors);
        Assert.Empty(inner.PathInfoRequests);
    }
}
