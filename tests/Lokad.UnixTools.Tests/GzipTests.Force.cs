using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed partial class GzipTests
{
    [Theory]
    [InlineData("gzip", "-f", false)]
    [InlineData("gzip", "-ff", false)]
    [InlineData("gzip", "-f -k", true)]
    [InlineData("gzip", "--keep --force", true)]
    [InlineData("gunzip", "-f", false)]
    [InlineData("gunzip", "--force -f", false)]
    [InlineData("gunzip", "-fk", true)]
    [InlineData("gunzip", "-k -f", true)]
    public async Task ForceReplacesRegularTargetsAndRespectsKeep(string command, string flags, bool keep)
    {
        var compress = command == "gzip";
        var source = compress ? "/a" : "/a.gz";
        var destination = compress ? "/a.gz" : "/a";
        var data = "hello"u8.ToArray();
        var input = compress ? data : CompressBytes(data);
        var host = new MockFileSystem();
        host.AddFile(source, input);
        host.AddFile(destination, "old");
        host.AddFile(destination + ".gzip-tmp", "occupied");

        Assert.Equal(0, await RunAsync(host, command, [..flags.Split(' '), source]));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        if (compress)
            AssertMember(host.ReadFileBytes(destination), data);
        else
            Assert.Equal(data, host.ReadFileBytes(destination));
        Assert.Equal(keep, host.FileExists(source));
        if (keep)
            Assert.Equal(input, host.ReadFileBytes(source));
        Assert.Equal("occupied", host.ReadFile(destination + ".gzip-tmp"));
        Assert.False(host.FileExists(destination + ".gzip-tmp.1"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("corrupt")]
    [InlineData("rename")]
    [InlineData("cancel")]
    public async Task UnpublishedReplacementPreservesBothFiles(string failure)
    {
        using var cancel = new CancellationTokenSource();
        var host = new MockFileSystem();
        var input = CompressBytes("new"u8.ToArray());
        if (failure == "corrupt")
            input[^8] ^= 0x80;
        if (failure == "rename")
            host.RenameEntryError = (_, _, _) => new FileTransferError(
                new OperationError("rename denied\n"), FileTransferOperand.Destination);
        if (failure == "cancel")
            host.BeforeRead = cancel.Cancel;
        host.AddFile("/a.gz", input);
        host.AddFile("/a", "old");
        var tool = Assert.IsType<Tools.Gzip>(Tools.Gzip.TryParse(BuildInvocation("gunzip", "-fv", "a.gz")));
        if (failure == "cancel")
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, cancel.Token));
        else
            Assert.Equal(1, await tool.ExecuteAsync(host, cancel.Token));

        Assert.DoesNotContain("replaced with", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(input, host.ReadFileBytes("/a.gz"));
        Assert.Equal("old", host.ReadFile("/a"));
        Assert.False(host.FileExists("/a.gzip-tmp"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(FilePathKind.File)]
    [InlineData(FilePathKind.SymbolicLink)]
    [InlineData(FilePathKind.Fifo)]
    [InlineData(FilePathKind.Directory)]
    public async Task ForceRefusesKnownAliasesAndNonregularDestinations(FilePathKind kind)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        var metadata = new FileMetadata(4, DateTimeOffset.UnixEpoch, FileAccessRights.Read,
            null, null, null, null, new FileIdentity(host, 7));
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, metadata));
        host.EnqueuePathInfo(new FilePathInfo(kind, metadata));
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueFileOpenResult(FileOpenResult.Failed(new OperationError("occupied\n") { Kind = OperationErrorKind.AlreadyExists }));
        host.EnqueueCloseDescriptor();
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        Assert.Equal(1, await RunAsync(host, "gzip", "-f", "a"));
        Assert.Equal(FileCreationMode.CreateNew, Assert.Single(host.WritableOpenRequests).CreationMode);
        Assert.Equal(FileLinkFollowing.NoFollow, host.PathInfoRequests[^1].LinkFollowing);
        Assert.Empty(host.DeleteFileRequests);
        Assert.Equal(new FileDescriptor(3), Assert.Single(host.ClosedDescriptors));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1F")]
    [InlineData("504B03")]
    [InlineData("FF000D0A80")]
    public async Task PlainBytesArePassedThroughWithoutChanges(string hex)
    {
        var bytes = Convert.FromHexString(hex);
        var host = new MockFileSystem();
        host.SetStandardInputBytes(bytes);
        Assert.Equal(0, await RunAsync(host, "gunzip", "-cf", "--force"));
        Assert.Equal(bytes, host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("1F8B")]
    [InlineData("1F8B0800")]
    [InlineData("504B0304")]
    [InlineData("1F9D")]
    public async Task TruncatedSignaturesNeverFallBackToPlainBytes(string hex)
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes(Convert.FromHexString(hex));
        Assert.Equal(1, await RunAsync(host, "gzip", "-dcf"));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.NotEmpty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task ForcedDecodingReplaysShortReadsAndValidatesEachMember()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        var payload = CompressBytes("ab"u8.ToArray()).Concat(CompressBytes("cd"u8.ToArray())).ToArray();
        for (var i = 0; i < payload.Length; i++)
            host.EnqueueByteReadResult(payload.AsMemory(i, 1), ByteReadResult.Success(1, i == payload.Length - 1));
        for (var i = 0; i < 4; i++)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        Assert.Equal(0, await RunAsync(host, "gunzip", "-f"));
        Assert.Equal("abcd"u8.ToArray(), host.Appends.SelectMany(a => a.Content).ToArray());
        Assert.Empty(host.ClosedDescriptors);
    }
}
