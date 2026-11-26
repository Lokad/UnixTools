using System;
using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed partial class TarTests
{
    [Theory]
    [InlineData(4090, 1, 0)]
    [InlineData(4091, 1, 1)]
    [InlineData(1, 63, 0)]
    [InlineData(1, 64, 1)]
    public async Task Tar_WorkingDirectoryCountsTowardPathLimits(
        int componentLength, int depth, int expectedStatus)
    {
        var name = string.Join('/', Enumerable.Repeat(new string('a', componentLength), depth));
        var host = new MockFileSystem();
        host.AddFile("/archive.tar", await CreateArchiveAsync(PathEntry(TarEntryFormat.Pax, TarEntryType.RegularFile, name)));
        var command = Assert.IsType<Tar>(Tar.TryParse(InvocationAt("tar", ["-xf", "/archive.tar"], "/work")));

        Assert.Equal(expectedStatus, await command.ExecuteAsync(host, CancellationToken.None));
        if (expectedStatus == 0)
            Assert.Equal("payload", host.ReadFile("/work/" + name));
        else
        {
            Assert.Contains("path exceeds", host.GetOutput(FileDescriptor.StdErr));
            Assert.False(host.FileExists("/work/" + name));
            Assert.Equal(FilePathKind.Missing, (await host.GetPathInfoAsync(new FilePathLookup(new ShellPath("/work/a"), FileLinkFollowing.Follow), FilePathInfoRequest.Metadata, CancellationToken.None)).Kind);
        }
        Assert.False(host.FileExists("/" + name));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(TarEntryFormat.Pax, 'x', 4095, "-xf", 0)]
    [InlineData(TarEntryFormat.Pax, 'x', 4096, "-xf", 1)]
    [InlineData(TarEntryFormat.Gnu, 'x', 4095, "-tf", 0)]
    [InlineData(TarEntryFormat.Gnu, 'x', 4096, "-tf", 1)]
    [InlineData(TarEntryFormat.Gnu, '\u754c', 4095, "-xf", 0)]
    [InlineData(TarEntryFormat.Gnu, '\u754c', 4096, "-xf", 1)]
    [InlineData(TarEntryFormat.Pax, '\u754c', 4095, "-tf", 0)]
    [InlineData(TarEntryFormat.Pax, '\u754c', 4096, "-tf", 1)]
    public async Task Tar_PathLengthIncludesAbsoluteLeadingSlash(
        TarEntryFormat format, char character, int length, string options, int expectedStatus)
    {
        var name = new string(character, length);
        var host = new MockFileSystem();
        host.AddFile("/archive.tar", await CreateArchiveAsync(PathEntry(format, TarEntryType.RegularFile, name)));
        var command = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", options, "/archive.tar")));

        Assert.Equal(expectedStatus, await command.ExecuteAsync(host, CancellationToken.None));
        if (expectedStatus == 0)
        {
            Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
            if (options == "-tf")
                Assert.Equal(name + "\n", host.GetOutput(FileDescriptor.StdOut));
            else
                Assert.Equal("payload", host.ReadFile("/" + name));
        }
        else
        {
            Assert.Contains("4096-character", host.GetOutput(FileDescriptor.StdErr));
            Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
            Assert.False(host.FileExists("/" + name));
        }
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(TarEntryFormat.Pax, TarEntryType.Directory, 64, false, 0)]
    [InlineData(TarEntryFormat.Pax, TarEntryType.Directory, 65, false, 1)]
    [InlineData(TarEntryFormat.Gnu, TarEntryType.Directory, 64, true, 0)]
    [InlineData(TarEntryFormat.Gnu, TarEntryType.Directory, 65, true, 1)]
    [InlineData(TarEntryFormat.Pax, TarEntryType.RegularFile, 64, true, 0)]
    [InlineData(TarEntryFormat.Pax, TarEntryType.RegularFile, 65, true, 1)]
    [InlineData(TarEntryFormat.Gnu, TarEntryType.RegularFile, 64, false, 0)]
    [InlineData(TarEntryFormat.Gnu, TarEntryType.RegularFile, 65, false, 1)]
    [InlineData(TarEntryFormat.Pax, TarEntryType.Directory, 512, true, 1)]
    public async Task Tar_PathDepthIsCheckedBeforeCreatingDirectories(
        TarEntryFormat format, TarEntryType type, int depth, bool gzip, int expectedStatus)
    {
        var name = string.Join('/', Enumerable.Repeat("a", depth));
        if (type == TarEntryType.Directory)
            name += "/";
        var archive = await CreateArchiveAsync(PathEntry(format, type, name));
        var host = new MockFileSystem();
        host.AddFile("/archive.tar", gzip ? CompressArchive(archive) : archive);
        var command = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", gzip ? "-xzf" : "-xf", "/archive.tar")));

        Assert.Equal(expectedStatus, await command.ExecuteAsync(host, CancellationToken.None));
        if (expectedStatus == 0)
        {
            var destination = new ShellPath("/" + name.TrimEnd('/'));
            if (type == TarEntryType.Directory)
                Assert.Equal(FilePathKind.Directory, (await host.GetPathInfoAsync(new FilePathLookup(destination, FileLinkFollowing.Follow), FilePathInfoRequest.Metadata, CancellationToken.None)).Kind);
            else
                Assert.Equal("payload", host.ReadFile(destination.Path));
            Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        }
        else
        {
            Assert.Contains("64-component limit", host.GetOutput(FileDescriptor.StdErr));
            Assert.Equal(FilePathKind.Missing, (await host.GetPathInfoAsync(new FilePathLookup(new ShellPath("/a"), FileLinkFollowing.Follow), FilePathInfoRequest.Metadata, CancellationToken.None)).Kind);
        }
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(TarEntryFormat.Pax, "-tf")]
    [InlineData(TarEntryFormat.Gnu, "-xf")]
    public async Task Tar_PathLimitChecksRawNameBeforeTrimming(TarEntryFormat format, string options)
    {
        var name = "safe" + new string('/', 4096);
        var host = new MockFileSystem();
        host.AddFile("/archive.tar", await CreateArchiveAsync(PathEntry(format, TarEntryType.Directory, name)));
        var command = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", options, "/archive.tar")));

        Assert.Equal(1, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("path exceeds", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(FilePathKind.Missing, (await host.GetPathInfoAsync(new FilePathLookup(new ShellPath("/safe"), FileLinkFollowing.Follow), FilePathInfoRequest.Metadata, CancellationToken.None)).Kind);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(TarEntryFormat.Pax, "-tf", "safe", 0)]
    [InlineData(TarEntryFormat.Pax, "-tf", "oversized", 1)]
    [InlineData(TarEntryFormat.Gnu, "-xf", "safe", 0)]
    [InlineData(TarEntryFormat.Gnu, "-xf", "oversized", 1)]
    public async Task Tar_PathLimitsApplyOnlyToSelectedMembers(
        TarEntryFormat format, string options, string filter, int expectedStatus)
    {
        var oversized = "oversized/" + string.Concat(Enumerable.Repeat("a/", 65));
        var host = new MockFileSystem();
        host.AddFile("/archive.tar", await CreateArchiveAsync(
            PathEntry(format, TarEntryType.RegularFile, oversized + "file"),
            PathEntry(format, TarEntryType.RegularFile, "safe/file")));
        var command = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", options, "/archive.tar", filter)));

        Assert.Equal(expectedStatus, await command.ExecuteAsync(host, CancellationToken.None));
        if (expectedStatus == 0)
        {
            Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
            if (options == "-tf")
                Assert.Equal("safe/file\n", host.GetOutput(FileDescriptor.StdOut));
            else
                Assert.Equal("payload", host.ReadFile("/safe/file"));
        }
        else
        {
            Assert.Contains("path exceeds", host.GetOutput(FileDescriptor.StdErr));
            Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
            Assert.False(host.FileExists("/safe/file"));
        }
        Assert.Equal(FilePathKind.Missing, (await host.GetPathInfoAsync(new FilePathLookup(new ShellPath("/oversized"), FileLinkFollowing.Follow), FilePathInfoRequest.Metadata, CancellationToken.None)).Kind);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tar_PathRejectionPreservesEarlierEntriesAndStdin(bool gzip)
    {
        var archive = await CreateArchiveAsync(
            PathEntry(TarEntryFormat.Pax, TarEntryType.RegularFile, "before"),
            PathEntry(TarEntryFormat.Pax, TarEntryType.RegularFile, "bad/" + new string('x', 4096)),
            PathEntry(TarEntryFormat.Pax, TarEntryType.RegularFile, "after"));
        var host = new MockFileSystem();
        host.SetStandardInputBytes(gzip ? CompressArchive(archive) : archive);
        var stderr = new FileDescriptor(9);
        var command = Assert.IsType<Tar>(Tar.TryParse(new CommandInvocation(
            "tar", [ShellValue.FromText(gzip ? "-xzf" : "-tf"), ShellValue.FromText("-")], currentDirectory: ShellPath.Root, [], FileDescriptor.StdIn, FileDescriptor.StdOut, stderr)));

        Assert.Equal(1, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("tar: member path exceeds the 4096-character or 64-component limit\n", host.GetOutput(stderr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        if (gzip)
        {
            Assert.Equal("payload", host.ReadFile("/before"));
            Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        }
        else
            Assert.Equal("before\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.False(host.FileExists("/after"));
        Assert.Equal(FilePathKind.Missing, (await host.GetPathInfoAsync(new FilePathLookup(new ShellPath("/bad"), FileLinkFollowing.Follow), FilePathInfoRequest.Metadata, CancellationToken.None)).Kind);
        Assert.Equal(0, host.OpenFileCount);
        Assert.False((await host.ReadBytesAsync(FileDescriptor.StdIn, new byte[1], CancellationToken.None)).IsError);
    }

    private static TarEntry PathEntry(TarEntryFormat format, TarEntryType type, string name)
    {
        TarEntry entry = format == TarEntryFormat.Pax ? new PaxTarEntry(type, name) : new GnuTarEntry(type, name);
        if (type == TarEntryType.RegularFile)
            entry.DataStream = new MemoryStream("payload"u8.ToArray(), writable: false);
        return entry;
    }

    private static byte[] CompressArchive(byte[] archive)
    {
        using var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
            gzip.Write(archive);
        return output.ToArray();
    }
}
