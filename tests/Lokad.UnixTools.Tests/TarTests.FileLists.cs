using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Tests.EndToEnd;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed partial class TarTests
{
    [Theory]
    [InlineData("-T")]
    [InlineData("--files-from")]
    public async Task Tar_FileList_ResolvesLiteralPathsAgainstWorkingDirectory(string option)
    {
        var host = new MockFileSystem();
        host.AddFile("/work/lists/sources.txt", "\na.txt\nfolder with spaces/été.txt\n padded.txt ");
        host.AddFile("/work/a.txt", "alpha");
        host.AddFile("/work/folder with spaces/été.txt", "bravo");
        host.AddFile("/work/ padded.txt ", "charlie");
        var command = Assert.IsType<Tar>(Tar.TryParse(InvocationAt(
            "tar", ["-cf", "/archive.tar", option, "lists/sources.txt"], "/work")));

        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        var target = new MockFileSystem();
        target.AddFile("/archive.tar", host.ReadFileBytes("/archive.tar"));
        var extract = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-xf", "/archive.tar")));
        Assert.Equal(0, await extract.ExecuteAsync(target, CancellationToken.None));
        Assert.Equal("alpha", target.ReadFile("/a.txt"));
        Assert.Equal("bravo", target.ReadFile("/folder with spaces/été.txt"));
        Assert.Equal("charlie", target.ReadFile("/ padded.txt "));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Tar_FileLists_CombineWithOperandsAndKeepOverlappingRoots()
    {
        var host = new MockFileSystem();
        host.AddFile("/first.txt", "/input/nested/a\n/input-neighbor/b\n");
        host.AddFile("/second.txt", "/input\n/input/nested/a\n");
        host.AddFile("/input/nested/a", "alpha");
        host.AddFile("/input-neighbor/b", "bravo");
        host.AddFile("/extra", "extra");
        var create = Assert.IsType<Tar>(Tar.TryParse(Invocation(
            "tar", "-cf", "/archive.tar", "-T", "/first.txt", "--files-from=/second.txt", "/extra")));

        Assert.Equal(0, await create.ExecuteAsync(host, CancellationToken.None));
        var list = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-tf", "/archive.tar")));
        Assert.Equal(0, await list.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("input/nested/a\ninput-neighbor/b\ninput/\ninput/nested/\ninput/nested/a\ninput/nested/a\nextra\n",
            host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Tar_FileList_StreamsFromFindThroughArchivePipeline()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/input/a.txt", "alpha"),
            ("/input/group with spaces/b.txt", "bravo")]);

        await using var result = await EndToEndHarness.RunScriptAsync(
            "find /input -type f | tar -czf - -T - | tar -tzf -", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("input/a.txt\ninput/group with spaces/b.txt\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tar_EmptyFileList_CreatesEmptyArchive(bool gzip)
    {
        var host = new MockFileSystem();
        host.AddFile("/files.txt", "\n\n");
        var create = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", gzip ? "-czf" : "-cf", "/archive.tar", "-T", "/files.txt")));

        Assert.Equal(0, await create.ExecuteAsync(host, CancellationToken.None));
        var list = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", gzip ? "-tzf" : "-tf", "/archive.tar")));
        Assert.Equal(0, await list.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-tf")]
    [InlineData("-xf")]
    public async Task Tar_FileLists_SelectMembersInArchiveOrder(string mode)
    {
        var host = new MockFileSystem();
        host.AddFile("/t", await SelectionArchiveAsync());
        host.SetStandardInput("d/b\0\0a\0missing");
        var command = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", mode, "t", "--null", "-T-")));
        Assert.Equal(2, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("tar: missing: Not found", host.GetOutput(FileDescriptor.StdErr));
        if (mode == "-tf")
        {
            Assert.Equal("a\nd/b\n", host.GetOutput(FileDescriptor.StdOut));
            Assert.False(host.FileExists("/a"));
        }
        else
        {
            Assert.Equal("A", host.ReadFile("/a"));
            Assert.Equal("B", host.ReadFile("/d/b"));
        }
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-cf t -T - --files-from=-")]
    [InlineData("-tf - -T-")]
    [InlineData("-x -T -")]
    public async Task Tar_FileLists_RejectCompetingStdinBeforeReadingOrWriting(string args)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("names\n");
        host.AddFile("/t", "original");
        var command = Assert.IsType<Error>(Tar.TryParse(BuildInvocation("tar", args.Split(' '))));
        Assert.Equal(2, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("both want standard input", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.ReadCallCount);
        Assert.Equal("original", host.ReadFile("/t"));
    }

    [Theory]
    [InlineData(2, "a\n", "a", "--null")]
    [InlineData(2, "a\n", "-Tp", "--null", "--null")]
    [InlineData(2, "a\n", "--null", "-Tz", "--no-null")]
    [InlineData(0, "a\nb\n", "-Tp", "--null", "b")]
    [InlineData(0, "a\nb\n", "--null", "-Tz", "--no-null", "-Tq")]
    public async Task Tar_ListDelimiterAfterFinalSourceIsDiagnosedAfterWriting(
        int status, string members, params string[] arguments)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "first");
        host.AddFile("/b", "second");
        host.AddFile("/p", "a\n");
        host.AddFile("/z", "a\0");
        host.AddFile("/q", "b\n");
        var create = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", ["-cf", "t", .. arguments])));

        Assert.Equal(status, await create.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(status == 0 ? "" : $"tar: {arguments[^1]} has no effect after the last input path\n",
            host.GetOutput(FileDescriptor.StdErr));
        var list = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", "-tf", "t")));
        Assert.Equal(0, await list.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(members, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Tar_FileLists_KeepPositionAndDelimiterAlongsideLiteralOperands()
    {
        var host = new MockFileSystem();
        host.AddFile("/p", "a\n");
        host.AddFile("/z", "with spaces\0\0-one\0-\0");
        host.AddFile("/q", "b\n");
        foreach (var name in new[] { "a", "with spaces", "-one", "-", "b", "c", "d", "--null" })
            host.AddFile("/" + name, "data");
        var command = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", "-cf", "t", "-Tp", "c",
            "--null", "--files-from=z", "d", "--no-null", "-T", "q", "--", "--null")));

        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        var list = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", "tf", "t")));
        Assert.Equal(0, await list.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("a\nc\nwith spaces\n-one\n-\nd\nb\n--null\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("p")]
    [InlineData("./p")]
    public async Task Tar_RepeatedFileList_IsReadOnceAndLaterInputsAreKept(string again)
    {
        var host = new MockFileSystem();
        host.AddFile("/p", "a\n");
        host.AddFile("/a", "A");
        host.AddFile("/b", "B");
        var command = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", "-cf", "t", "-Tp", "-T", again, "b")));
        Assert.Equal(2, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("already read", host.GetOutput(FileDescriptor.StdErr));
        var list = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", "tf", "t")));
        Assert.Equal(0, await list.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("a\nb\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("/../escape\n", "invalid path")]
    [InlineData("/input\r\n", "invalid path")]
    [InlineData("/input\0\n", "invalid path")]
    [InlineData("/archive.tar\n", "archive file is inside an input path")]
    public async Task Tar_InvalidFileList_PreservesArchive(string contents, string error)
    {
        var host = new MockFileSystem();
        host.AddFile("/files.txt", contents);
        host.AddFile("/archive.tar", "preserve");
        var command = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-cf", "/archive.tar", "-T", "/files.txt")));

        Assert.Equal(1, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("preserve", host.ReadFile("/archive.tar"));
        Assert.Contains(error, host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-cf /archive.tar -T /missing")]
    [InlineData("-cf /archive.tar a --files-from=/missing")]
    [InlineData("-tf /archive.tar -T /missing")]
    [InlineData("-cf - -T /missing")]
    public async Task Tar_MissingFileList_PreservesArchive(string arguments)
    {
        var host = new MockFileSystem();
        host.AddFile("/archive.tar", "preserve");
        host.AddFile("/a", "data");
        var command = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", arguments.Split(' '))));

        Assert.Equal(2, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal("preserve", host.ReadFile("/archive.tar"));
        Assert.Contains("/missing", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Tar_InvalidUtf8FileList_PreservesArchive()
    {
        var host = new MockFileSystem();
        host.AddFile("/files.txt", new byte[] { 0xFF, 10 });
        host.AddFile("/archive.tar", "preserve");
        var command = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-cf", "/archive.tar", "-T", "/files.txt")));

        Assert.Equal(1, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("preserve", host.ReadFile("/archive.tar"));
        Assert.Contains("invalid UTF-8", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Tar_FileList_ReportsReadFailureAndLeavesStdinOpen()
    {
        var host = new MockFileSystem();
        host.SetStandardInput("/input\n");
        host.AddFile("/input", "content");
        var command = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-cf", "/archive.tar", "-T", "-")));

        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.False((await host.ReadBytesAsync(FileDescriptor.StdIn, new byte[1], CancellationToken.None)).IsError);
        Assert.Equal(0, host.OpenFileCount);

        // An invalid descriptor returns a read failure rather than throwing an IOException.
        var failure = Assert.IsType<Tar>(Tar.TryParse(new CommandInvocation(
            "tar", [ShellValue.FromText("-cf"), ShellValue.FromText("/untouched.tar"), ShellValue.FromText("-T"), ShellValue.FromText("-")], currentDirectory: ShellPath.Root, [],
            stdIn: new FileDescriptor(99), stdOut: null, stdErr: null)));
        Assert.Equal(1, await failure.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("tar: -: Bad file descriptor\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.False(host.FileExists("/untouched.tar"));
    }

    [Fact]
    public async Task Tar_FileList_RejectsOversizedPathsBeforeCreatingArchive()
    {
        var host = new MockFileSystem();
        host.AddFile("/files.txt", new string('x', 4096));
        var command = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-cf", "/archive.tar", "-T", "/files.txt")));

        Assert.Equal(1, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("path exceeds", host.GetOutput(FileDescriptor.StdErr));
        Assert.False(host.FileExists("/archive.tar"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tar_FileList_ReadFailureOrCancellationClosesInput(bool cancel)
    {
        using var cancellation = new CancellationTokenSource();
        var host = new MockFileSystem();
        host.AddFile("/files.txt", "/input\n");
        host.AddFile("/archive.tar", "preserve");
        host.BeforeRead = () =>
        {
            if (cancel)
                cancellation.Cancel();
            else
                throw new IOException("list read failed");
        };
        var command = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-cf", "/archive.tar", "-T", "/files.txt")));

        if (cancel)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => command.ExecuteAsync(host, cancellation.Token));
        else
        {
            Assert.Equal(1, await command.ExecuteAsync(host, cancellation.Token));
            Assert.Contains("list read failed", host.GetOutput(FileDescriptor.StdErr));
        }
        Assert.Equal("preserve", host.ReadFile("/archive.tar"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tar_FileList_BoundsLongRecordsAndManyPaths(bool longRecord)
    {
        const long MemoryBudgetBytes = 64L * 1024 * 1024;
        var host = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(MemoryBudgetBytes) };
        host.AddFile("/files.txt", longRecord
            ? new string('x', 17 * 1024 * 1024)
            : string.Concat(Enumerable.Repeat("/a\n", 130_000)));
        host.AddFile("/archive.tar", "preserve");
        var command = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-cf", "/archive.tar", "-T", "/files.txt")));

        Assert.Equal(1, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("preserve", host.ReadFile("/archive.tar"));
        Assert.Contains("memory budget", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }
}
