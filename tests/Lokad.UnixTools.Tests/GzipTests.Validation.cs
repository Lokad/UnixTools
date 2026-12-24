using System.Buffers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed partial class GzipTests
{
    [Theory]
    [InlineData("gzip", "link", FilePathKind.SymbolicLink, 1)]
    [InlineData("gunzip", "link.gz", FilePathKind.SymbolicLink, 1)]
    [InlineData("gzip", "pipe", FilePathKind.Fifo, 2)]
    [InlineData("gunzip", "pipe.gz", FilePathKind.Fifo, 2)]
    [InlineData("gzip", "dir", FilePathKind.Directory, 2)]
    public async Task NamedOutputRequiresARegularInput(string command, string name, FilePathKind kind, int status)
    {
        var host = new TestOperationVisitor([])
        {
            RecordAppends = true,
            PathResolutions = [FilePathResolutionResult.Success(FilePathInfo.FromKind(kind))
                with { File = FileSnapshotResult.NotFile(kind) }]
        };
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        Assert.Equal(status, await RunAsync(host, command, name));
        var lookup = Assert.Single(Assert.Single(host.ResolutionBatches));
        Assert.Equal(FileLinkFollowing.NoFollow, lookup.LinkFollowing);
        Assert.Equal("/" + name, lookup.Path);
        Assert.Empty(host.WritableOpenRequests);
        Assert.Empty(host.DeleteFileRequests);
        Assert.Empty(host.ClosedDescriptors);
        Assert.Equal(FileDescriptor.StdErr, Assert.Single(host.Appends).Descriptor);
    }

    [Theory]
    [InlineData("-t")]
    [InlineData("-c")]
    public async Task StreamModesFollowTheFinalLinkWithoutMutation(string mode)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        var member = CompressBytes("abc"u8.ToArray());
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult(member, ByteReadResult.Success(member.Length, true));
        host.EnqueueCloseDescriptor();
        if (mode == "-c")
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        Assert.Equal(0, await RunAsync(host, "gunzip", mode, "link.gz"));
        Assert.Equal(FileLinkFollowing.Follow, Assert.Single(Assert.Single(host.ResolutionBatches)).LinkFollowing);
        Assert.Empty(host.WritableOpenRequests);
        Assert.Empty(host.DeleteFileRequests);
        Assert.Equal(new FileDescriptor(3), Assert.Single(host.ClosedDescriptors));
        if (mode == "-c")
            Assert.Equal("abc"u8.ToArray(), Assert.Single(host.Appends).Content);
        else
            Assert.Empty(host.Appends);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task OccupiedOutputPreservesBothFilesEvenOnALateCollision(bool decompress, bool late)
    {
        var input = decompress ? "/a.gz" : "/a";
        var output = decompress ? "/a" : "/a.gz";
        var payload = decompress ? CompressBytes("hi"u8.ToArray()) : "hi"u8.ToArray();
        var host = new MockFileSystem();
        host.AddFile(input, payload);
        if (late)
            host.BeforeWritableOpen = path => host.AddFile(path.Path, "kept");
        else
            host.AddFile(output, "kept");
        host.BeforeDeleteFile = _ => throw new InvalidOperationException("Unexpected deletion");

        Assert.Equal(2, await RunAsync(host, decompress ? "gunzip" : "gzip", input));
        Assert.Equal(payload, host.ReadFileBytes(input));
        Assert.Equal("kept", host.ReadFile(output));
        Assert.Contains("already exists", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(decompress ? 1 : 0, host.ReadCallCount);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("gzip", "/a.gz", 0)]
    [InlineData("gzip", "/a.GZ", 0)]
    [InlineData("gunzip", "/dir/.gz", 2)]
    [InlineData("gunzip", "/dir/..gz", 2)]
    [InlineData("gunzip", "/dir/...gz", 2)]
    public async Task InvalidDerivedNameNeverOpensAnOutput(string name, string path, int status)
    {
        var host = new MockFileSystem
        {
            BeforeWritableOpen = _ => throw new InvalidOperationException("Unexpected output open")
        };
        host.AddFile(path, "old");

        Assert.Equal(status, await RunAsync(host, name, path));
        Assert.Equal("old", host.ReadFile(path));
        Assert.Contains("suffix", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task ErrorOutranksWarningAndLaterFilesAreStillProcessed()
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "A");
        host.AddFile("/a.gz", "old");
        host.AddFile("/b", "B");

        Assert.Equal(1, await RunAsync(host, "gzip", "missing", "a", "b"));
        Assert.Equal("A", host.ReadFile("/a"));
        Assert.Equal("old", host.ReadFile("/a.gz"));
        Assert.False(host.FileExists("/b"));
        AssertMember(host.ReadFileBytes("/b.gz"), "B"u8);
        Assert.Contains("missing", host.GetOutput(FileDescriptor.StdErr));
        Assert.Contains("already exists", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EveryIncompleteMemberPreservesTheArchiveAndRemovesPartialOutput(bool secondMember)
    {
        var prefix = secondMember ? CompressBytes("first"u8.ToArray()) : [];
        var member = CompressBytes("hello\n"u8.ToArray());
        // A complete first member by itself is valid.
        for (var length = secondMember ? 1 : 0; length < member.Length; length++)
        {
            var host = new MockFileSystem();
            byte[] truncated = [..prefix, ..member[..length]];
            host.AddFile("/x.gz", truncated);

            var status = await RunAsync(host, "gunzip", "x.gz");
            Assert.True(status == 1, $"Accepted {length} of {member.Length} bytes");
            Assert.Equal(truncated, host.ReadFileBytes("/x.gz"));
            Assert.False(host.FileExists("/x"));
            Assert.Contains(secondMember && length == 1 ? "unexpected end of file" : "invalid compressed data",
                host.GetOutput(FileDescriptor.StdErr));
            Assert.Equal(0, host.OpenFileCount);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(8)]
    [InlineData(4)]
    public async Task RejectsMalformedHeaderCrcAndLength(int trailerOffset)
    {
        var member = CompressBytes("hello\n"u8.ToArray());
        member[trailerOffset == 0 ? 0 : member.Length - trailerOffset] ^= 0x40;
        var host = new MockFileSystem();
        host.AddFile("/x.gz", member);

        Assert.Equal(1, await RunAsync(host, "gunzip", "x.gz"));
        Assert.Equal(member, host.ReadFileBytes("/x.gz"));
        Assert.False(host.FileExists("/x"));
        Assert.Contains("invalid compressed data", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(25)]
    [InlineData(65536)]
    public async Task ConcatenatedMembersWorkAcrossShortReads(int window)
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = window };
        byte[] archive = [..CompressBytes("first"u8.ToArray()), ..CompressBytes("second"u8.ToArray())];
        host.AddFile("/x.gz", archive);

        Assert.Equal(0, await RunAsync(host, "gunzip", "x.gz"));
        Assert.Equal("firstsecond", host.ReadFile("/x"));
        Assert.False(host.FileExists("/x.gz"));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmptyFileProducesACompleteMember(bool stdout)
    {
        var host = new MockFileSystem();
        host.AddFile("/x", "");

        Assert.Equal(0, await RunAsync(host, "gzip", stdout ? ["-c", "x"] : ["x"]));
        AssertMember(stdout ? host.GetOutputBytes(FileDescriptor.StdOut) : host.ReadFileBytes("/x.gz"), []);
        Assert.Equal(stdout, host.FileExists("/x"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedOutputIsRemovedAndTheSourceRemains(bool decompress)
    {
        var path = decompress ? "/a.gz" : "/a";
        var payload = decompress ? CompressBytes("hi"u8.ToArray()) : "hi"u8.ToArray();
        var host = new MockFileSystem { FailOpenFileAppends = true };
        host.AddFile(path, payload);

        Assert.Equal(1, await RunAsync(host, decompress ? "gunzip" : "gzip", path));
        Assert.Equal(payload, host.ReadFileBytes(path));
        Assert.False(host.FileExists(decompress ? "/a" : "/a.gz"));
        Assert.NotEmpty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CloseFailureCannotAuthorizeInputDeletion(bool outputFails)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueOpenFileDescriptor(4);
        var member = CompressBytes("abc"u8.ToArray());
        host.EnqueueByteReadResult(member, ByteReadResult.Success(member.Length, reachedEoF: true));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        if (outputFails)
        {
            host.EnqueueCloseDescriptorResult(new OperationError("output close failed\n"));
            host.EnqueueDeleteFileResult(null);
            host.EnqueueCloseDescriptor();
        }
        else
        {
            host.EnqueueCloseDescriptor();
            host.EnqueueCloseDescriptorResult(new OperationError("input close failed\n"));
        }

        Assert.Equal(1, await RunAsync(host, "gunzip", "x.gz"));
        Assert.Equal(FileCreationMode.CreateNew, Assert.Single(host.WritableOpenRequests).CreationMode);
        Assert.Equal([new FileDescriptor(4), new FileDescriptor(3)], host.ClosedDescriptors);
        if (outputFails)
            Assert.Equal("/x", Assert.Single(host.DeleteFileRequests).Path);
        else
            Assert.Empty(host.DeleteFileRequests);
        Assert.Equal(FileDescriptor.StdErr, host.Appends[^1].Descriptor);
        Assert.Contains(outputFails ? "output close failed" : "input close failed",
            System.Text.Encoding.UTF8.GetString(host.Appends[^1].Content));
    }

    [Fact]
    public async Task FailedReadWithACompleteMemberDoesNotAuthorizeInputDeletion()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueOpenFileDescriptor(4);
        var member = CompressBytes("abc"u8.ToArray());
        host.EnqueueByteReadResult(member, ByteReadResult.Failure(member.Length, new OperationError("input failed\n"), true));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueCloseDescriptorException(new IOException("secondary output close"));
        host.EnqueueDeleteFileResult(null);
        host.EnqueueCloseDescriptorException(new IOException("secondary input close"));

        Assert.Equal(1, await RunAsync(host, "gunzip", "x.gz"));
        Assert.Equal("/x", Assert.Single(host.DeleteFileRequests).Path);
        Assert.Equal([new FileDescriptor(4), new FileDescriptor(3)], host.ClosedDescriptors);
        Assert.Equal("abc"u8.ToArray(), host.Appends[0].Content);
        Assert.Equal("gzip: x.gz: input failed\n"u8.ToArray(), host.Appends[^1].Content);
    }

    [Fact]
    public async Task CancellationDiscardsPartialOutputAndReleasesBothDescriptors()
    {
        using var cancellation = new CancellationTokenSource();
        var host = new MockFileSystem { BeforeRead = cancellation.Cancel };
        var member = CompressBytes("abc"u8.ToArray());
        host.AddFile("/x.gz", member);
        var tool = Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation("gunzip", "x.gz")));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, cancellation.Token));
        Assert.False(host.FileExists("/x"));
        Assert.Equal(member, host.ReadFileBytes("/x.gz"));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("gzip", "/x")]
    [InlineData("gunzip", "/x.gz")]
    public async Task MemoryRefusalPrecedesFileCreation(string command, string input)
    {
        var host = new MockFileSystem
        {
            MemoryBudget = new Hosting.Memory.MemoryGovernor(0),
            BeforeWritableOpen = _ => throw new InvalidOperationException("Unexpected file creation")
        };
        host.AddFile(input, "kept");

        Assert.Equal(1, await RunAsync(host, command, input));
        Assert.Equal("kept", host.ReadFile(input));
        Assert.Contains("memory budget exhausted", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("gzip", "-t", false)]
    [InlineData("gzip", "--test", true)]
    [InlineData("gunzip", "-ctt", false)]
    [InlineData("gunzip", "--test", true)]
    public async Task TestModeValidatesEveryMemberWithoutFileEffects(string name, string option, bool truncated)
    {
        var host = new MockFileSystem
        {
            BeforeWritableOpen = _ => throw new InvalidOperationException("Unexpected file creation"),
            BeforeDeleteFile = _ => throw new InvalidOperationException("Unexpected file deletion")
        };
        byte[] archive = [..CompressBytes("one"u8.ToArray()), ..CompressBytes("two"u8.ToArray())];
        if (truncated)
            archive = archive[..^1];
        host.AddFile("/data.bin", archive);
        host.AddFile("/next.gz", CompressBytes("next"u8.ToArray()));

        Assert.Equal(truncated ? 1 : 0, await RunAsync(host, name, option, "data.bin", "next.gz"));
        Assert.Equal(truncated ? 1 : 2, host.ResolutionBatches.Count);
        Assert.Equal(archive, host.ReadFileBytes("/data.bin"));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal(truncated, host.GetOutput(FileDescriptor.StdErr).Length > 0);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TestModeBorrowsStdinAndIgnoresStdout(bool corrupt)
    {
        var member = CompressBytes("abc"u8.ToArray());
        if (corrupt)
            member[^8] ^= 0x80;
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult(member, ByteReadResult.Success(member.Length, true));
        if (corrupt)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(corrupt ? 1 : 0, await RunAsync(host, "gzip", "-tc", "--test", "-"));
        Assert.Empty(host.WritableOpenRequests);
        Assert.Empty(host.ClosedDescriptors);
        Assert.Empty(host.DeleteFileRequests);
        if (corrupt)
            Assert.Equal(FileDescriptor.StdErr, Assert.Single(host.Appends).Descriptor);
        else
            Assert.Empty(host.Appends);
    }

    private static void AssertMember(byte[] data, ReadOnlySpan<byte> expected)
    {
        // Use an independent decoder that explicitly verifies the entire member on both runtimes.
        using var decoder = Lokad.GZip.GZipStream.CreateSpanDecoder();
        var buffer = new byte[expected.Length + 1];
        Assert.Equal(OperationStatus.Done, decoder.Read(data, buffer, out var consumed, out var written, isFinalInput: true));
        Assert.Equal(data.Length, consumed);
        Assert.Equal(expected, buffer.AsSpan(0, written));
    }

    private static Task<int> RunAsync(IShellHost host, string command, params string[] arguments) =>
        Assert.IsType<Gzip>(Gzip.TryParse(BuildInvocation(command, arguments))).ExecuteAsync(host, CancellationToken.None);
}
