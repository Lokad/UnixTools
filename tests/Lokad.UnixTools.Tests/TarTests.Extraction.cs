using System.Formats.Tar;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed partial class TarTests
{
    [Theory]
    [InlineData("--strip-components=bad")]
    [InlineData("--strip-components=bad --strip-components=1")]
    [InlineData("--strip-components=1 --strip-components=bad")]
    [InlineData("--strip-components=-0")]
    [InlineData("--strip-components=18446744073709551616")]
    public async Task InvalidStripCountStopsBeforeOpeningTheArchive(string options)
    {
        var host = new MockFileSystem();
        host.AddFile("/t", "original");
        var tool = Assert.IsType<Error>(Tar.TryParse(BuildInvocation("tar", ["-tf", "t", .. options.Split(' ')])));
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Contains("Invalid number of elements", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.ReadCallCount);
        Assert.Equal("original", host.ReadFile("/t"));
    }

    [Theory]
    [InlineData("./sub/a", 0, "/sub/a")]
    [InlineData("./sub/a", 1, "/sub/a")]
    [InlineData("./sub/a", 2, "/a")]
    [InlineData("./sub/a", 3, null)]
    [InlineData("sub/./a", 0, "/sub/a")]
    [InlineData("sub/./a", 1, "/a")]
    [InlineData("sub//a", 0, "/sub/a")]
    [InlineData("././a", 1, "/a")]
    public async Task ExtractCountsStoredComponentsAndResolvesDotDirectories(string name, int strip, string? expected)
    {
        var host = new MockFileSystem();
        using var content = new MemoryStream("A"u8.ToArray());
        host.AddFile("/t", await CreateArchiveAsync(
            new PaxTarEntry(TarEntryType.Directory, "./"),
            new PaxTarEntry(TarEntryType.RegularFile, name) { DataStream = content }));
        var tool = UnixToolRegistry.All.Factories["tar"](BuildInvocation("tar", "-xf", "t", $"--strip-components={strip}"));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected == "/sub/a", host.FileExists("/sub/a"));
        Assert.Equal(expected == "/a", host.FileExists("/a"));
        if (expected != null)
            Assert.Equal("A", host.ReadFile(expected));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-xOf", "A")]
    [InlineData("-tf", "./a\n")]
    public async Task DotDirectoryPreservesStoredSelectionAndStdout(string mode, string expected)
    {
        var host = new MockFileSystem { CreateDirectoryOverride = _ => throw new InvalidOperationException() };
        using var content = new MemoryStream("A"u8.ToArray());
        host.AddFile("/t", await CreateArchiveAsync(
            new PaxTarEntry(TarEntryType.Directory, "./"),
            new PaxTarEntry(TarEntryType.RegularFile, "./a") { DataStream = content }));
        var tool = UnixToolRegistry.All.Factories["tar"](BuildInvocation("tar", mode, "t", "./a"));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("--one-top-level=out", "/out/d/b")]
    [InlineData("--one-top-level=first --one-top-level=next/out", "/next/out/d/b")]
    [InlineData("--one-top-level=first --one-top-level", "/data/d/b")]
    [InlineData("-C base --one-top-level=next", "/base/next/d/b")]
    [InlineData("-C base --one-top-level=next --strip-components=1", "/base/next/b")]
    public async Task TopLevelUsesTheFinalChoiceBeneathTheSelectedDirectory(string flags, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/base/keep", "keep");
        host.AddFile("/archives/data.tar", await SelectionArchiveAsync());
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar",
            ["-xf", "archives/data.tar", .. flags.Split(' '), "d/b"])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("B", host.ReadFile(expected));
        Assert.False(host.FileExists("/d/b"));
        Assert.False(host.FileExists("/first/d/b"));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("--one-top-level=../outside")]
    [InlineData("--one-top-level=/absolute")]
    [InlineData("--one-top-level")]
    public void UnsafeOrUnknownTopLevelIsRejectedBeforeExtraction(string flag) =>
        Assert.IsType<Error>(Tar.TryParse(BuildInvocation("tar", "-xf", "t", flag)));

    [Fact]
    public async Task TopLevelDoesNotCreateDirectoriesForStdout()
    {
        var host = new MockFileSystem();
        host.AddFile("/t", await SelectionArchiveAsync());
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", "-xOf", "t", "--one-top-level=out")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("AB", host.GetOutput(FileDescriptor.StdOut));
        var path = new FilePathLookup(new ShellPath("/out"), FileLinkFollowing.Follow);
        Assert.Equal(FilePathKind.Missing, (await host.GetPathInfoAsync(path, FilePathInfoRequest.KindOnly, CancellationToken.None)).Kind);
    }

    [Theory]
    [InlineData("-xkkf t", 2)]
    [InlineData("-x --keep-old-files -f t", 2)]
    [InlineData("-xf t --skip-old-files --skip-old-files", 0)]
    public async Task Extraction_ClaimsFilesExclusivelyAndContinuesAfterOccupiedName(string args, int status)
    {
        var host = new MockFileSystem();
        host.AddFile("/t", await SelectionArchiveAsync());
        host.BeforeWritableOpen = path =>
        {
            if (path.Path == "/a")
                host.AddFile("/a", "arrived");
        };
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", args.Split(' '))));
        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("arrived", host.ReadFile("/a"));
        Assert.Equal("B", host.ReadFile("/d/b"));
        if (status == 0)
            Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        else
            Assert.Contains("tar: a: Cannot open: File exists", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(null, "new", false)]
    [InlineData(9, "new", false)]
    [InlineData(10, "old", true)]
    [InlineData(11, "old", true)]
    public async Task KeepNewerComparesMemberTimeBeforeOpeningOutput(int? seconds, string expected, bool warned)
    {
        var host = new MockFileSystem();
        host.AddFile("/t", await TimedArchiveAsync());
        if (seconds.HasValue)
            host.AddFile("/a", "old", DateTimeOffset.FromUnixTimeSeconds(seconds.Value));
        if (warned)
            host.BeforeWritableOpen = _ => Assert.Fail("Unexpected file creation");
        host.AddFile("/a.tar-tmp", "reserved");
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", "-xf", "t", "--keep-newer-files", "--keep-newer-files")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.ReadFile("/a"));
        Assert.Equal("reserved", host.ReadFile("/a.tar-tmp"));
        Assert.False(host.FileExists("/a.tar-tmp.1"));
        Assert.Equal(warned, host.GetOutput(FileDescriptor.StdErr).Length > 0);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("arrival", "other")]
    [InlineData("change", "other")]
    [InlineData("write", "old")]
    [InlineData("close", "old")]
    [InlineData("rename", "old")]
    [InlineData("cancel", "old")]
    public async Task KeepNewerPreservesChangedFilesAndCleansUpFailures(string failure, string expected)
    {
        using var cancel = new CancellationTokenSource();
        var host = new MockFileSystem();
        host.AddFile("/t", await TimedArchiveAsync());
        if (failure == "arrival")
            host.BeforeWritableOpen = path => host.AddFile(path.Path, "other");
        else
            host.AddFile("/a", "old", DateTimeOffset.UnixEpoch);
        host.FailOpenFileAppends = failure == "write";
        host.AfterDescriptorClose = _ =>
        {
            if (failure == "change")
                host.AddFile("/a", "other", DateTimeOffset.FromUnixTimeSeconds(12));
            if (failure == "cancel")
                cancel.Cancel();
            return failure == "close" ? new OperationError("close failed\n") : null;
        };
        if (failure == "rename")
            host.RenameEntryError = (_, _, _) => new FileTransferError(
                new OperationError("rename denied\n"), FileTransferOperand.Destination);
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", "-xf", "t", "--keep-newer-files")));
        if (failure == "cancel")
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, cancel.Token));
        else
        {
            Assert.Equal(1, await tool.ExecuteAsync(host, cancel.Token));
            Assert.NotEmpty(host.GetOutputBytes(FileDescriptor.StdErr));
        }
        Assert.Equal(expected, host.ReadFile("/a"));
        Assert.False(host.FileExists("/a.tar-tmp"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-m")]
    [InlineData("--touch -m")]
    [InlineData("--no-same-owner --no-same-owner")]
    [InlineData("--no-same-permissions --no-same-permissions")]
    public async Task HostMetadataSwitchesLeavePayloadUnchanged(string flags)
    {
        var host = new MockFileSystem();
        host.AddFile("/t", await TimedArchiveAsync());
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", ["-xf", "t", .. flags.Split(' ')])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("new", host.ReadFile("/a"));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-tf t --full-time", "a\n")]
    [InlineData("-tvf t", "1970-01-01 00:00 a\n")]
    [InlineData("-tvf t --full-time --full-time", "1970-01-01 00:00:10 a\n")]
    public async Task FullTimeChangesDetailedListingsOnly(string flags, string ending)
    {
        var host = new MockFileSystem();
        host.AddFile("/t", await TimedArchiveAsync());
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", flags.Split(' '))));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        var actual = host.GetOutput(FileDescriptor.StdOut);
        if (flags.StartsWith("-tf", StringComparison.Ordinal))
            Assert.Equal(ending, actual);
        else
            Assert.EndsWith(ending, actual);
    }

    private static async Task<byte[]> TimedArchiveAsync()
    {
        using var data = new MemoryStream("new"u8.ToArray());
        return await CreateArchiveAsync(new PaxTarEntry(TarEntryType.RegularFile, "a")
        {
            DataStream = data,
            ModificationTime = DateTimeOffset.FromUnixTimeSeconds(10)
        });
    }

    [Theory]
    [InlineData("-xkf t --keep-newer-files")]
    [InlineData("-xf t --keep-newer-files -k")]
    [InlineData("-xf t --skip-old-files --keep-newer-files")]
    [InlineData("-xf t --keep-newer-files --skip-old-files")]
    [InlineData("-xkf t --skip-old-files")]
    [InlineData("-xf t --skip-old-files -k")]
    [InlineData("-xf t --strip-components=-1 --strip-components=1")]
    [InlineData("-xf t --strip-components=invalid")]
    public void Extraction_RejectsConflictingAndInvalidPolicies(string args) =>
        Assert.IsType<Error>(Tar.TryParse(BuildInvocation("tar", args.Split(' '))));

    [Theory]
    [InlineData("--skip-old-files")]
    [InlineData("-k")]
    public async Task Extraction_ReportsFailureToPublishAnExclusiveOutput(string option)
    {
        var host = new MockFileSystem();
        host.AddFile("/t", await SelectionArchiveAsync());
        host.AfterDescriptorClose = _ => new OperationError("publish failed\n") { Kind = OperationErrorKind.AlreadyExists };
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", "-xf", "t", option)));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("tar: a: publish failed", host.GetOutput(FileDescriptor.StdErr));
        Assert.False(host.FileExists("/d/b"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("xOvf t d a", "AB", "a\nd/\nd/b\n")]
    [InlineData("-xOOvf t --strip-components=1", "B", "d/b\n")]
    [InlineData("-xf t --to-stdout --strip-components=1 --strip-components=2", "", "")]
    [InlineData("-tf t --strip-components=2", "a\nd/\nd/b\n", "")]
    public async Task Extraction_StreamsInArchiveOrderWithoutCreatingAnyFiles(string args, string stdout, string stderr)
    {
        var host = new MockFileSystem
        {
            BeforeWritableOpen = _ => Assert.Fail("Unexpected file creation"),
            CreateDirectoryOverride = _ => throw new InvalidOperationException("Unexpected directory creation")
        };
        host.AddFile("/t", await SelectionArchiveAsync());
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", args.Split(' '))));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(stdout, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(stderr, host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExtractToStdout_StopsOnTerminalWriteAndClosesArchive(bool failed)
    {
        var files = new MockFileSystem();
        files.AddFile("/t", await SelectionArchiveAsync());
        var host = new TestOperationVisitor([]) { FileHost = files, RecordAppends = true };
        host.EnqueueAppendResult(failed ? DescriptorWriteResult.WriteFailure : DescriptorWriteResult.Closed);
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", "-xOf", "t")));
        Assert.Equal(failed ? 1 : 0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("A"u8.ToArray(), Assert.Single(host.Appends, a => a.Descriptor == FileDescriptor.StdOut).Content);
        Assert.Equal(failed, files.GetOutput(FileDescriptor.StdErr).Length > 0);
        Assert.Single(host.ClosedDescriptors);
        Assert.Equal(0, files.OpenFileCount);
    }

    [Theory]
    [InlineData("-xf t --strip-components=1", "B", 0)]
    [InlineData("-xkf t --strip-components=1", "A", 2)]
    [InlineData("-xf t --strip-components=1 --skip-old-files", "A", 0)]
    public async Task Extraction_AppliesCollisionPolicyAfterStripping(string args, string result, int status)
    {
        var host = new MockFileSystem();
        using var a = new MemoryStream("A"u8.ToArray());
        using var b = new MemoryStream("B"u8.ToArray());
        host.AddFile("/t", await CreateArchiveAsync(
            new PaxTarEntry(TarEntryType.RegularFile, "one/file") { DataStream = a },
            new PaxTarEntry(TarEntryType.RegularFile, "two/file") { DataStream = b }));
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", args.Split(' '))));
        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(result, host.ReadFile("/file"));
        Assert.False(host.FileExists("/one/file"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-xf")]
    [InlineData("-xOf")]
    public async Task Extraction_CannotStripAwayTraversal(string option)
    {
        var host = new MockFileSystem();
        using var content = new MemoryStream("A"u8.ToArray());
        host.AddFile("/t", await CreateArchiveAsync(new PaxTarEntry(TarEntryType.RegularFile, "../a") { DataStream = content }));
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", option, "t", "--strip-components=1")));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.NotEmpty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.False(host.FileExists("/a"));
        Assert.Equal(0, host.OpenFileCount);
    }
}
