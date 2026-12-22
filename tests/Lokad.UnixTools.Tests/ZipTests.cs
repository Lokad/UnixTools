using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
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
        Assert.Equal(["explicit.txt", " space ", "-option"], archive.Entries.Select(entry => entry.FullName));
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

        Assert.Equal(1, await create.ExecuteAsync(fs, CancellationToken.None));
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

        Assert.Equal(1, await create.ExecuteAsync(fs, CancellationToken.None));
        Assert.Contains("conflicting archive member: shared.txt", fs.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, fs.OpenFileCount);
        Assert.Equal(1, fs.ReadCallCount);
        using var archive = new ZipArchive(new MemoryStream(fs.ReadFileBytes("/archive.zip")), ZipArchiveMode.Read);
        Assert.Equal("shared.txt", Assert.Single(archive.Entries).FullName);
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
    // Stored member a=A whose payload was changed to X without updating either CRC.
    public static byte[] BadCrcArchive() => Convert.FromBase64String(
            "UEsDBBQAAAAAAAAAIQCLntnTAQAAAAEAAAABAAAAYVhQSwECFAMUAAAAAAAAACEAi57Z0wEAAAABAAAAAQAAAAAAAAAAAAAAgAEAAAAAYVBLBQYAAAAAAQABAC8AAAAgAAAAAAA=");

    public static CommandInvocation Invocation(string command, params string[] arguments) =>
        new(command, new List<string>(arguments).Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
}
