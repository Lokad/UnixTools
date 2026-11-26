using System;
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

public sealed class ZipMetadataLimitTests
{
    [Theory]
    [InlineData(9999, 0, false)]
    [InlineData(10000, 0, false)]
    [InlineData(10000, 0, true)]
    [InlineData(10001, 0, true)]
    public async Task SharedAllowance_CoversFilesAndDirectories(int fileCount, int expectedStatus, bool junkPaths)
    {
        var host = new MockFileSystem();
        for (var i = 0; i < fileCount; i++)
            host.AddFile($"/input/{i:D5}", Array.Empty<byte>());
        var command = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation(
            "zip", junkPaths ? "-rj" : "-r", "/archive.zip", "/input")));

        Assert.Equal(expectedStatus, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(0, host.OpenFileCount);
        using var archive = new ZipArchive(new MemoryStream(host.ReadFileBytes("/archive.zip")), ZipArchiveMode.Read);
        Assert.Equal(fileCount + (junkPaths ? 0 : 1), archive.Entries.Count);
        Assert.Equal(fileCount, host.ReadCallCount);
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));

        var extracted = await ExtractAsync(host.ReadFileBytes("/archive.zip"));
        var prefix = junkPaths ? "/" : "/input/";
        Assert.True(extracted.FileExists(prefix + (fileCount - 1).ToString("D5")));
        Assert.False(extracted.FileExists(prefix + fileCount.ToString("D5")));
    }

    [Fact]
    public async Task SharedAllowance_CoversAllInputRoots()
    {
        var host = new MockFileSystem();
        for (var i = 0; i < 5000; i++)
        {
            host.AddFile($"/left/{i:D4}", Array.Empty<byte>());
            host.AddFile($"/right/{i:D4}", Array.Empty<byte>());
        }
        var command = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation(
            "zip", "-r", "/archive.zip", "/left", "/right")));

        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
        using var archive = new ZipArchive(new MemoryStream(host.ReadFileBytes("/archive.zip")), ZipArchiveMode.Read);
        Assert.Equal(10002, archive.Entries.Count);
        Assert.Contains(archive.Entries, entry => entry.FullName == "right/");
        Assert.Equal(10000, host.ReadCallCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Archive_SkipsRootAndOutputArchive(bool junkPaths)
    {
        var host = new MockFileSystem();
        for (var i = 0; i < 10000; i++)
            host.AddFile($"/{i:D5}", Array.Empty<byte>());
        var command = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation(
            "zip", junkPaths ? "-rj" : "-r", "/archive.zip", "/")));

        // Reusing a parsed command must start a fresh budget for each archive.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
            Assert.Equal(0, host.OpenFileCount);
            using var archive = new ZipArchive(new MemoryStream(host.ReadFileBytes("/archive.zip")), ZipArchiveMode.Read);
            Assert.Equal(10000, archive.Entries.Count);
            Assert.Null(archive.GetEntry("archive.zip"));
        }
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    public async Task NameStorageSharesAllowanceAcrossExplicitOperands(bool exceedsLimit, bool directory, bool junkPaths)
    {
        // Mixed ASCII and Unicode names account for decoded and encoded storage.
        // Directory names include the trailing slash added by zip.
        var suffixLength = directory ? 1 : 0;
        var names = Enumerable.Range(0, 341)
            .Select(i => i.ToString("D3") + new string('x', 4092 - suffixLength))
            .Append("\u00e9" + new string('z', 1705 - suffixLength))
            .ToArray();
        const long RefusedAllowanceBytes = 4L * 1024 * 1024;
        const long AcceptedAllowanceBytes = 8L * 1024 * 1024;
        var host = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(
            exceedsLimit ? RefusedAllowanceBytes : AcceptedAllowanceBytes) };
        foreach (var name in names)
        {
            if (directory)
                host.AddDirectory("/" + name);
            else
                host.AddFile("/" + name, Array.Empty<byte>());
        }
        var errorDescriptor = new FileDescriptor(9);
        string[] options = junkPaths ? ["-j", "/archive.zip"] : ["/archive.zip"];
        var command = Assert.IsType<Zip>(Zip.TryParse(new CommandInvocation(
            "zip", options.Concat(names.Select(name => "/" + name)).Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [],
            FileDescriptor.StdIn, FileDescriptor.StdOut, errorDescriptor)));

        Assert.Equal(exceedsLimit ? 1 : 0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        using var archive = new ZipArchive(new MemoryStream(host.ReadFileBytes("/archive.zip")), ZipArchiveMode.Read);
        if (exceedsLimit)
            Assert.InRange(archive.Entries.Count, 1, names.Length - 1);
        else
            Assert.Equal(names.Length, archive.Entries.Count);
        Assert.Equal(directory ? 0 : archive.Entries.Count, host.ReadCallCount);
        if (exceedsLimit)
        {
            Assert.Contains("shared memory budget exhausted", host.GetOutput(errorDescriptor));
            Assert.Null(archive.GetEntry(names[^1] + (directory ? "/" : "")));
        }
        else
            Assert.Empty(host.GetOutput(errorDescriptor));

        var extracted = await ExtractAsync(host.ReadFileBytes("/archive.zip"));
        foreach (var name in names.Take(archive.Entries.Count))
        {
            var info = await extracted.GetPathInfoAsync(new FilePathLookup(new ShellPath("/" + name), FileLinkFollowing.Follow), FilePathInfoRequest.Metadata, CancellationToken.None);
            Assert.Equal(directory ? FilePathKind.Directory : FilePathKind.File, info.Kind);
        }
    }

    [Theory]
    [InlineData('x', 4095, false, 0)]
    [InlineData('x', 4096, false, 1)]
    [InlineData('\u754c', 4095, false, 0)]
    [InlineData('\u754c', 4096, false, 1)]
    [InlineData('x', 4095, true, 0)]
    [InlineData('x', 4096, true, 1)]
    public async Task PathLengthLimit_MatchesUnzip(
        char character, int length, bool directory, int expectedStatus)
    {
        var name = new string(character, length);
        var host = new MockFileSystem();
        if (directory)
            host.AddDirectory("/" + name);
        else
            host.AddFile("/" + name, "payload");
        var command = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation(
            "zip", "/archive.zip", "/" + name)));

        Assert.Equal(expectedStatus, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(0, host.OpenFileCount);
        using var archive = new ZipArchive(new MemoryStream(host.ReadFileBytes("/archive.zip")), ZipArchiveMode.Read);
        if (expectedStatus == 0)
        {
            Assert.Equal(name + (directory ? "/" : ""), Assert.Single(archive.Entries).FullName);
            Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
            var extracted = await ExtractAsync(host.ReadFileBytes("/archive.zip"));
            if (directory)
                Assert.Equal(FilePathKind.Directory,
                    (await extracted.GetPathInfoAsync(new FilePathLookup(new ShellPath("/" + name), FileLinkFollowing.Follow), FilePathInfoRequest.Metadata, CancellationToken.None)).Kind);
            else
                Assert.Equal("payload", extracted.ReadFile("/" + name));
        }
        else
        {
            Assert.Empty(archive.Entries);
            Assert.Contains("4096-character", host.GetOutput(FileDescriptor.StdErr));
            Assert.Equal(0, host.ReadCallCount);
        }
    }

    [Theory]
    [InlineData(64, false, false, 0)]
    [InlineData(65, false, false, 1)]
    [InlineData(64, true, false, 0)]
    [InlineData(65, true, false, 1)]
    [InlineData(64, false, true, 0)]
    [InlineData(65, false, true, 1)]
    public async Task PathDepthLimit_MatchesUnzip(int depth, bool directory, bool recursive, int expectedStatus)
    {
        var path = "/" + string.Join('/', Enumerable.Repeat("a", depth));
        var host = new MockFileSystem();
        if (directory)
            host.AddDirectory(path);
        else
            host.AddFile(path, "payload");
        var command = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip",
            recursive ? ["-r", "/archive.zip", "/a"] : ["/archive.zip", path])));

        Assert.Equal(expectedStatus, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(0, host.OpenFileCount);
        if (expectedStatus != 0)
        {
            Assert.Contains("64-component limit", host.GetOutput(FileDescriptor.StdErr));
            Assert.Equal(0, host.ReadCallCount);
        }
        else
            Assert.Empty(host.GetOutput(FileDescriptor.StdErr));

        var extracted = await ExtractAsync(host.ReadFileBytes("/archive.zip"));
        var info = await extracted.GetPathInfoAsync(new FilePathLookup(new ShellPath(path), FileLinkFollowing.Follow), FilePathInfoRequest.Metadata, CancellationToken.None);
        Assert.Equal(expectedStatus != 0 ? FilePathKind.Missing
            : directory ? FilePathKind.Directory : FilePathKind.File, info.Kind);
        if (expectedStatus == 0 && !directory)
            Assert.Equal("payload", extracted.ReadFile(path));
    }

    [Theory]
    [InlineData(64, 0)]
    [InlineData(65, 1)]
    public async Task JunkPaths_BoundsTraversalThroughOmittedDirectories(int depth, int expectedStatus)
    {
        var host = new MockFileSystem();
        host.AddDirectory("/" + string.Join('/', Enumerable.Repeat("a", depth)));
        var command = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation(
            "zip", "-rj", "/archive.zip", "/a")));

        Assert.Equal(expectedStatus, await command.ExecuteAsync(host, CancellationToken.None));
        if (expectedStatus == 0)
            Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        else
            Assert.Contains("64-component limit", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, host.ReadCallCount);
        using var archive = new ZipArchive(new MemoryStream(host.ReadFileBytes("/archive.zip")), ZipArchiveMode.Read);
        Assert.Empty(archive.Entries);
    }

    [Fact]
    public async Task LimitError_SurvivesClosedStdoutDuringFinalization()
    {
        var name = new string('x', 4096);
        var host = new MockFileSystem { AppendRemainsOpen = false };
        host.AddFile("/" + name, Array.Empty<byte>());
        var command = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "-", "/" + name)));

        Assert.Equal(1, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("4096-character", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, host.ReadCallCount);
    }

    [Fact]
    public async Task Cancellation_ClosesInputAndArchiveDescriptors()
    {
        using var cancellation = new CancellationTokenSource();
        var host = new MockFileSystem { BeforeRead = cancellation.Cancel };
        host.AddFile("/input.txt", "content");
        var command = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "/archive.zip", "/input.txt")));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => command.ExecuteAsync(host, cancellation.Token));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task ReadFailure_ClosesInputAndArchiveDescriptors()
    {
        var host = new MockFileSystem { BeforeRead = () => throw new IOException("read failed") };
        host.AddFile("/input.txt", "content");
        var command = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "/archive.zip", "/input.txt")));

        Assert.Equal(1, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("read failed", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    private static async Task<MockFileSystem> ExtractAsync(byte[] archiveBytes)
    {
        var host = new MockFileSystem();
        host.AddFile("/archive.zip", archiveBytes);
        var command = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", "/archive.zip")));

        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
        return host;
    }
}
