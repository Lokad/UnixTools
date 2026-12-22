using System.Formats.Tar;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed partial class TarTests
{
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
