using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Files;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed class ZipTests
{
    [Fact]
    public async Task Zip_HelpPrintsUsage()
    {
        var fs = new MockFileSystem();
        var help = Assert.IsAssignableFrom<IShellTool>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "--help")));

        Assert.Equal(0, await help.ExecuteAsync(fs, CancellationToken.None));
        Assert.Contains("Usage: zip", fs.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("-q, --quiet", fs.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("-j, --junk-paths", fs.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("-@", fs.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("out.zip")]
    [InlineData("-")]
    public async Task DashStreamsBorrowedBytesOnceBetweenOperands(string output)
    {
        var files = new MockFileSystem();
        files.AddFile("/a", "a");
        files.AddFile("/b", "b");
        files.AddFile("/-", "literal");
        var data = new byte[200000];
        new Random(7).NextBytes(data);
        files.SetStandardInputBytes(data);
        var host = new TestOperationVisitor([]) { FileHost = files };
        var zip = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "-q", output, "a", "a", "-", "b", "-")));
        Assert.Equal(0, await zip.ExecuteAsync(host, CancellationToken.None));
        var result = output == "-" ? files.GetOutputBytes(FileDescriptor.StdOut) : files.ReadFileBytes("/out.zip");
        using var archive = new ZipArchive(new MemoryStream(result));
        Assert.Equal(["a", "-", "b"], archive.Entries.Select(e => e.FullName));
        using var bytes = new MemoryStream();
        await using var stream = archive.Entries[1].Open();
        await stream.CopyToAsync(bytes);
        Assert.Equal(data, bytes.ToArray());
        Assert.DoesNotContain(FileDescriptor.StdIn, host.ClosedDescriptors);
        Assert.DoesNotContain(FileDescriptor.StdOut, host.ClosedDescriptors);
        Assert.Empty(files.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, files.OpenFileCount);
    }

    [Theory]
    [InlineData("a\n", "-@", "-")]
    [InlineData("a\n", "-", "-@")]
    [InlineData("a\n-\n", "-@")]
    public async Task FilenameListConsumesInputBeforeTheDashMember(string input, params string[] args)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "file");
        host.SetStandardInput(input);
        var zip = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", ["out.zip", .. args])));
        Assert.Equal(0, await zip.ExecuteAsync(host, CancellationToken.None));
        using var archive = new ZipArchive(new MemoryStream(host.ReadFileBytes("/out.zip")));
        Assert.Equal(["a", "-"], archive.Entries.Select(e => e.FullName));
        Assert.Equal(0, archive.Entries[1].Length);
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-", "./-")]
    [InlineData("./-", "-")]
    public async Task DashCollisionFailsBeforeReadingInputOrReplacingAnArchive(string first, string second)
    {
        var host = new MockFileSystem();
        host.AddFile("/-", "literal");
        host.AddFile("/out.zip", "sentinel");
        host.SetStandardInput("unread");
        var zip = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "out.zip", first, second)));
        Assert.Equal(16, await zip.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("sentinel", host.ReadFile("/out.zip"));
        Assert.Equal(0, host.ReadCallCount);
        Assert.Contains("conflicting", host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task FilteredDashDoesNotConsumeStdin()
    {
        var host = new MockFileSystem();
        host.SetStandardInput("unread");
        var zip = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "out.zip", "-", "-x-")));
        Assert.Equal(12, await zip.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(0, host.ReadCallCount);
        Assert.False(host.FileExists("/out.zip"));
    }

    [Fact]
    public async Task FailedStdinAfterSomeBytesClosesOnlyTheOwnedOutput()
    {
        var files = new MockFileSystem();
        var host = new TestOperationVisitor([]) { FileHost = files };
        host.EnqueueByteReadResult("abc"u8.ToArray(), ByteReadResult.Failure(3, new OperationError("partial read\n"), false));
        var zip = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "out.zip", "-")));
        Assert.Equal(1, await zip.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("zip: -: partial read\n", files.GetOutput(FileDescriptor.StdErr));
        Assert.NotEqual(FileDescriptor.StdIn, Assert.Single(host.ClosedDescriptors));
        Assert.Equal(0, files.OpenFileCount);
    }

    [Theory]
    [InlineData("-f", 0, 12)]
    [InlineData("-u", 0, 12)]
    [InlineData("-f", 4, 0)]
    [InlineData("-u", 4, 0)]
    public async Task UpdatesCompareDashTimestampBeforeConsumingStdin(string flag, int seconds, int expected)
    {
        var host = new MockFileSystem();
        var clock = new DateTestClock { Now = DateTimeOffset.FromUnixTimeSeconds(1700000000) };
        host.SetStandardInput("old");
        var create = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "out.zip", "-")));
        Assert.Equal(0, await create.ExecuteAsync(host, clock, CancellationToken.None));
        clock.Now = clock.Now.AddSeconds(seconds);
        host.SetStandardInput("new");
        var borrowed = false;
        host.BeforeDescriptorRead = descriptor => borrowed |= descriptor == FileDescriptor.StdIn;
        var update = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", flag, "out.zip", "-")));
        Assert.Equal(expected, await update.ExecuteAsync(host, clock, CancellationToken.None));
        Assert.Equal(expected == 0, borrowed);
        using var archive = new ZipArchive(new MemoryStream(host.ReadFileBytes("/out.zip")));
        using var reader = new StreamReader(Assert.Single(archive.Entries).Open());
        Assert.Equal(expected == 0 ? "new" : "old", await reader.ReadToEndAsync());
        Assert.Equal(0, host.OpenFileCount);
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task DashAdmissionFailureDoesNotReadOrClaimOutput()
    {
        var budget = new Hosting.Memory.MemoryGovernor(256);
        var host = new MockFileSystem { MemoryBudget = budget };
        var zip = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "out.zip", "-")));
        Assert.Equal(1, await zip.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("memory budget", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.ReadCallCount);
        Assert.False(host.FileExists("/out.zip"));
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public async Task DashStopsOnStdoutClosureOrFailure(bool failed, int status)
    {
        var host = new TestOperationVisitor([]) { FileHost = new MockFileSystem() };
        host.EnqueueByteReadResult("data"u8.ToArray(), ByteReadResult.Success(4, true));
        host.EnqueueAppendResult(failed ? DescriptorWriteResult.Failure(new OperationError("write failed\n"))
            : DescriptorWriteResult.Closed);
        var zip = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "-", "-")));
        Assert.Equal(status, await zip.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.ClosedDescriptors);
    }

    [Fact]
    public async Task CancelledStdinUpdatePreservesPreviousArchive()
    {
        using var cancellation = new CancellationTokenSource();
        var host = new MockFileSystem();
        host.AddFile("/a", "old");
        var create = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "out.zip", "a")));
        Assert.Equal(0, await create.ExecuteAsync(host, CancellationToken.None));
        var previous = host.ReadFileBytes("/out.zip");
        host.SetStandardInput("new");
        host.BeforeDescriptorRead = descriptor =>
        {
            if (descriptor == FileDescriptor.StdIn)
                cancellation.Cancel();
        };
        var update = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "out.zip", "-")));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => update.ExecuteAsync(host, cancellation.Token));
        Assert.Equal(previous, host.ReadFileBytes("/out.zip"));
        Assert.False(host.FileExists("/out.zip.zip-tmp"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("/archive.zip -@")]
    [InlineData("/archive.zip -qj@")]
    [InlineData("-@ /archive.zip -@")]
    [InlineData("-q -@ -@ /archive.zip")]
    public async Task Zip_StdinCombinesLiteralNamesWithOperands(string arguments)
    {
        var fs = new MockFileSystem();
        fs.AddFile("/explicit.txt", "explicit");
        fs.AddFile("/ space ", "spaces");
        fs.AddFile("/-option", "dash");
        fs.SetStandardInput("\n space \n-option");
        var create = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip",
            [..arguments.Split(' '), "explicit.txt"])));

        var exitCode = await create.ExecuteAsync(fs, CancellationToken.None);
        Assert.True(exitCode == 0, fs.GetOutput(FileDescriptor.StdErr));

        using var archive = new ZipArchive(new MemoryStream(fs.ReadFileBytes("/archive.zip")), ZipArchiveMode.Read);
        Assert.Equal([" space ", "-option", "explicit.txt"], archive.Entries.Select(entry => entry.FullName));
        Assert.Empty(fs.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, fs.OpenFileCount);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\n\n")]
    public async Task Zip_EmptyStdinPreservesExistingArchive(string input)
    {
        var fs = new MockFileSystem();
        fs.AddFile("/archive.zip", "keep");
        fs.SetStandardInput(input);
        var create = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "-@", "/archive.zip", "-@")));

        Assert.Equal(12, await create.ExecuteAsync(fs, CancellationToken.None));
        Assert.Equal("zip: Nothing to do\n", fs.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("keep", fs.ReadFile("/archive.zip"));
    }

    [Fact]
    public async Task Zip_StdinIsBoundedBeforeOpeningArchive()
    {
        var fs = new MockFileSystem();
        fs.AddFile("/archive.zip", "keep");
        fs.SetStandardInput(new string('x', 17 * 1024 * 1024));
        var create = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "-@", "/archive.zip")));

        Assert.Equal(1, await create.ExecuteAsync(fs, CancellationToken.None));
        Assert.Contains("memory budget", fs.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("keep", fs.ReadFile("/archive.zip"));
    }

    [Theory]
    [InlineData("file\r\n")]
    [InlineData("file\0\n")]
    public async Task Zip_InvalidStdinFilenamePreservesArchive(string input)
    {
        var fs = new MockFileSystem();
        fs.AddFile("/file", "payload");
        fs.AddFile("/archive.zip", "keep");
        fs.SetStandardInput(input);
        var create = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "-@", "/archive.zip")));

        Assert.Equal(1, await create.ExecuteAsync(fs, CancellationToken.None));
        Assert.Contains("invalid path", fs.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("keep", fs.ReadFile("/archive.zip"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Zip_StdinRejectsPathLimitsBeforeOpeningArchive(bool excessiveDepth)
    {
        var fs = new MockFileSystem();
        var name = excessiveDepth ? string.Concat(Enumerable.Repeat("./", 65)) + "file" : new string('a', 4096);
        fs.AddFile(excessiveDepth ? "/file" : "/" + name, "payload");
        fs.AddFile("/archive.zip", "keep");
        fs.SetStandardInput(name + "\n");
        var create = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "-@", "/archive.zip")));

        Assert.Equal(1, await create.ExecuteAsync(fs, CancellationToken.None));
        Assert.Contains("path exceeds", fs.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("keep"u8.ToArray(), fs.ReadFileBytes("/archive.zip"));
        Assert.Equal(0, fs.OpenFileCount);
    }

    [Fact]
    public async Task Zip_StdinBudgetsPathsExpandedAgainstWorkingDirectory()
    {
        var fs = new MockFileSystem();
        var directory = new ShellPath("/" + new string('x', 4000));
        fs.AddFile(directory.Path + "/f", "payload");
        fs.AddFile("/archive.zip", "keep");
        fs.SetStandardInput(string.Concat(Enumerable.Repeat("f\n", 10000)));
        var invocation = new CommandInvocation("zip", [ShellValue.FromText("-@"), ShellValue.FromText("/archive.zip")],
            directory, [], stdIn: null, stdOut: null, stdErr: null);
        var create = Assert.IsType<Zip>(Zip.TryParse(invocation));

        Assert.Equal(1, await create.ExecuteAsync(fs, CancellationToken.None));
        Assert.Contains("memory budget", fs.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("keep"u8.ToArray(), fs.ReadFileBytes("/archive.zip"));
        Assert.Equal(0, fs.OpenFileCount);
    }

    [Fact]
    public async Task Zip_InvalidUtf8StdinPreservesArchive()
    {
        var fs = new MockFileSystem();
        fs.AddFile("/archive.zip", "keep");
        fs.SetStandardInputBytes([0xFF, 10]);
        var create = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "-@", "/archive.zip")));

        Assert.Equal(1, await create.ExecuteAsync(fs, CancellationToken.None));
        Assert.Contains("invalid UTF-8", fs.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("keep"u8.ToArray(), fs.ReadFileBytes("/archive.zip"));
        Assert.Equal(0, fs.OpenFileCount);
    }

    [Theory]
    [InlineData("-j")]
    [InlineData("--junk-paths")]
    [InlineData("-qj")]
    public async Task Zip_JunkPaths_BundlesExplicitFilesByBasename(string options)
    {
        var fs = new MockFileSystem();
        fs.AddFile("/left/a.txt", "alpha");
        fs.AddFile("/right/b.txt", "bravo");
        var create = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip",
            [.. options.Split(' '), "/left/archive.zip", "/left", "/left/a.txt", "/right/b.txt"])));

        Assert.Equal(0, await create.ExecuteAsync(fs, CancellationToken.None));

        using var archive = new ZipArchive(new MemoryStream(fs.ReadFileBytes("/left/archive.zip")), ZipArchiveMode.Read);
        Assert.Equal(["a.txt", "b.txt"], archive.Entries.Select(entry => entry.FullName));
        foreach (var entry in archive.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            Assert.Equal(entry.FullName == "a.txt" ? "alpha" : "bravo", await reader.ReadToEndAsync());
        }
        Assert.Empty(fs.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fs.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, fs.OpenFileCount);
    }

    [Theory]
    [InlineData("-rqj")]
    [InlineData("--recurse --junk-paths")]
    public async Task Zip_JunkPaths_RecursesWithoutDirectoryEntries(string options)
    {
        var fs = new MockFileSystem();
        fs.AddFile("/input/a.txt", "alpha");
        fs.AddFile("/input/nested/b.txt", "bravo");
        fs.AddDirectory("/input/empty");
        var create = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip",
            [.. options.Split(' '), "/archive.zip", "/input"])));

        Assert.Equal(0, await create.ExecuteAsync(fs, CancellationToken.None));

        using var archive = new ZipArchive(new MemoryStream(fs.ReadFileBytes("/archive.zip")), ZipArchiveMode.Read);
        Assert.Equal(["a.txt", "b.txt"], archive.Entries.Select(entry => entry.FullName));
        Assert.Empty(fs.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Zip_JunkPaths_RejectsConflictingBasenames(bool recursive)
    {
        var fs = new MockFileSystem();
        fs.AddFile("/input/left/shared.txt", "left");
        fs.AddFile("/input/right/shared.txt", "right");
        string[] arguments = recursive
            ? ["-rj", "/archive.zip", "/input"]
            : ["-j", "/archive.zip", "/input/left/shared.txt", "/input/right/shared.txt"];
        var create = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", arguments)));

        Assert.Equal(16, await create.ExecuteAsync(fs, CancellationToken.None));
        Assert.Contains("conflicting archive member: shared.txt", fs.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, fs.OpenFileCount);
        Assert.Equal(0, fs.ReadCallCount);
        Assert.False(fs.FileExists("/archive.zip"));
    }

    [Theory]
    [InlineData("-r")]
    [InlineData("-q -r")]
    [InlineData("--quiet -r")]
    [InlineData("-qr")]
    [InlineData("-rq")]
    public async Task Zip_Create_ArchivesFilesAndDirectoriesQuietly(string options)
    {
        var fs = new MockFileSystem();
        fs.AddFile("/input/a.txt", "alpha\n");
        fs.AddFile("/input/nested/b.txt", "bravo\n");

        var create = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip",
            [..options.Split(' '), "/archive.zip", "/input"])));
        Assert.Equal(0, await create.ExecuteAsync(fs, CancellationToken.None));
        Assert.Empty(fs.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fs.GetOutput(FileDescriptor.StdErr));

        using var archive = new ZipArchive(new MemoryStream(fs.ReadFileBytes("/archive.zip")), ZipArchiveMode.Read);
        Assert.Equal(["input/", "input/a.txt", "input/nested/", "input/nested/b.txt"], archive.Entries.Select(entry => entry.FullName));
        var nestedFile = Assert.Single(archive.Entries, entry => entry.FullName == "input/nested/b.txt");
        using var reader = new StreamReader(nestedFile.Open());
        Assert.Equal("bravo\n", await reader.ReadToEndAsync());
    }

    [Fact]
    public async Task Zip_WithoutRecurse_OnlyAddsDirectoryEntry()
    {
        var fs = new MockFileSystem();
        fs.AddFile("/input/a.txt", "alpha\n");
        var create = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "/archive.zip", "/input")));
        Assert.Equal(0, await create.ExecuteAsync(fs, CancellationToken.None));

        using var archive = new ZipArchive(new MemoryStream(fs.ReadFileBytes("/archive.zip")), ZipArchiveMode.Read);
        Assert.Single(archive.Entries);
        Assert.Equal("input/", archive.Entries[0].FullName);
    }

    [Fact]
    public async Task Zip_Create_PrunesOverlappingInputs()
    {
        var fs = new MockFileSystem();
        fs.AddFile("/input/a.txt", "alpha\n");
        var create = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation(
            "zip", "-r", "/archive.zip", "/input", "/input/a.txt")));
        Assert.Equal(0, await create.ExecuteAsync(fs, CancellationToken.None));

        using var archive = new ZipArchive(new MemoryStream(fs.ReadFileBytes("/archive.zip")), ZipArchiveMode.Read);
        Assert.Equal(1, archive.Entries.Count(entry => entry.FullName == "input/a.txt"));
    }

    [Theory]
    [InlineData("-r", "/dir")]
    [InlineData("-rj", "/dir")]
    [InlineData("-j", "/dir/archive.zip")]
    public async Task Zip_Create_RejectsArchiveInsideInputPath(string options, string input)
    {
        var fs = new MockFileSystem();
        fs.AddFile("/dir/file.txt", "content\n");
        fs.AddFile("/dir/archive.zip", "keep");

        var create = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation(
            "zip", options, "/dir/archive.zip", input)));

        Assert.Equal(1, await create.ExecuteAsync(fs, CancellationToken.None));
        Assert.Contains("archive file is inside an input path", fs.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("keep", fs.ReadFile("/dir/archive.zip"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("-q")]
    [InlineData("--quiet")]
    [InlineData("-j")]
    public async Task Zip_Create_RejectsConfiguredExtensions(string options)
    {
        var fs = new MockFileSystem();
        fs.AddFile("/input.sample", "content\n");

        var create = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation(
            "zip", [..options.Split(' ', StringSplitOptions.RemoveEmptyEntries), "/archive.zip", "/input.sample"]), new UnixToolOptions([".sample"], new Dictionary<string, string>())));

        Assert.Equal(1, await create.ExecuteAsync(fs, CancellationToken.None));
        Assert.Contains("file excluded from archive", fs.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(fs.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Zip_Create_ClampsFutureTimestamp()
    {
        var fs = new MockFileSystem();
        fs.AddFile("/a.txt", "future\n", new DateTimeOffset(9999, 12, 31, 23, 59, 59, TimeSpan.Zero));
        var create = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "/archive.zip", "/a.txt")));
        Assert.Equal(0, await create.ExecuteAsync(fs, CancellationToken.None));
    }

    [Fact]
    public void Zip_Create_RejectsInvalidCompressionLevel()
    {
        Assert.IsType<Error>(Zip.TryParse(ZipTestHelpers.Invocation(
            "zip", "--compression-level", "10", "/archive.zip", "/a.txt")));
    }
}

internal static class ZipTestHelpers
{
    internal static MockFileSystem Archive(string name, ReadOnlySpan<byte> data, byte system, bool text)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
            entry.LastWriteTime = new DateTimeOffset(2023, 1, 1, 0, 0, 0, TimeSpan.Zero);
            using var member = entry.Open();
            member.Write(data);
        }
        var bytes = buffer.ToArray();
        // Pin both central-directory fields independently of the OS running the test.
        var header = bytes.AsSpan().LastIndexOf("PK\x01\x02"u8);
        Assert.True(header >= 0);
        bytes[header + 5] = system;
        bytes[header + 36] = text ? (byte)1 : (byte)0;
        var host = new MockFileSystem();
        host.AddFile("/t.zip", bytes);
        return host;
    }

    // Stored member a=A whose payload was changed to X without updating either CRC.
    public static byte[] BadCrcArchive() => Convert.FromBase64String(
            "UEsDBBQAAAAAAAAAIQCLntnTAQAAAAEAAAABAAAAYVhQSwECFAMUAAAAAAAAACEAi57Z0wEAAAABAAAAAQAAAAAAAAAAAAAAgAEAAAAAYVBLBQYAAAAAAQABAC8AAAAgAAAAAAA=");

    public static CommandInvocation Invocation(string command, params string[] arguments) =>
        new(command, new List<string>(arguments).Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
}
