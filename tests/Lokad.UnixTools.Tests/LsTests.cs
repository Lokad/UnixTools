using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed partial class LsTests
{
    [Fact]
    public async Task Ls_DisappearingListedEntryKeepsZeroSizeForSortingAndOutput()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Directory, default));
        host.EnqueueDirectoryEntries([new DirectoryEntry("gone", FilePathKind.File), new DirectoryEntry("kept", FilePathKind.File)]);
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Missing, default));
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File,
            new FileMetadata(4, DateTimeOffset.UnixEpoch, FileAccessRights.Read | FileAccessRights.Write | FileAccessRights.Execute, null, null, specialModeBits: null, ownershipMatch: null, identity: null)));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", "-lS", "/")));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        var output = Assert.Single(host.Appends);
        Assert.Equal(FileDescriptor.StdOut, output.Descriptor);
        Assert.Equal("-rwxrwxrwx 4 kept\n-rwxrwxrwx 0 gone\n"u8.ToArray(), output.Content);
    }

    [Fact]
    public async Task Ls_ListsDirectory()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/docs");
        fileSystem.AddFile("/readme.md", "readme");

        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", "/")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("docs\nreadme.md\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(DirectoryMetadataRequest.None, Assert.Single(fileSystem.DirectoryMetadataRequests));
    }

    [Fact]
    public async Task Ls_LongFormatShowsSizes()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "data");

        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", "-l", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("-rwxrwxrwx 4 /file.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Ls_HumanSize()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", new string('a', 2048));

        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", "-lh", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("-rwxrwxrwx 2K /file.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Ls_LongFormatShowsReadOnlyDirectoryPermissions()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/docs", permission: FileTreePermission.ReadOnly);

        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", "-l", "/")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("dr-xr-xr-x 0 docs\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Ls_DirectoryAsEntryDoesNotListChildren()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/tmp");
        fileSystem.AddFile("/tmp/script.sh", "echo hi\n");

        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", "-d", "/tmp")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/tmp\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Ls_LongDirectoryAsEntryUsesDirectoryMetadata()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/tmp");
        fileSystem.AddFile("/tmp/script.sh", "echo hi\n");

        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", "-ld", "/tmp")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("drwxrwxrwx 0 /tmp\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Ls_SortsBySize()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/b.txt", new string('b', 10));
        fileSystem.AddFile("/a.txt", new string('a', 1));

        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", "-S", "/")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("b.txt\na.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Ls_MultiplePathsWithDirectoryShowHeaders()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/dir");
        fileSystem.AddFile("/dir/a.sample", "a");
        fileSystem.AddFile("/b.sample", "b");

        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", "/dir", "/b.sample")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("/dir:\na.sample\n\n/b.sample:\n/b.sample\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Ls_DirectoryAsEntryMultiplePathsDoNotShowHeaders()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/clean/GroupA");
        fileSystem.AddDirectory("/clean/Groupa");
        fileSystem.AddFile("/clean/GroupA/a.sample", "a");
        fileSystem.AddFile("/clean/Groupa/b.sample", "b");

        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", "-ld", "/clean/GroupA", "/clean/Groupa")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(
            "drwxrwxrwx 0 /clean/GroupA\n" +
            "drwxrwxrwx 0 /clean/Groupa\n",
            fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Ls_DirectoryAsEntryRecursiveDoesNotShowHeaders()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/tmp");
        fileSystem.AddFile("/tmp/script.sh", "echo hi\n");

        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", "-dR", "/tmp")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/tmp\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Ls_TimeStyleFormatsLongOutput()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile(
            "/file.txt",
            "data",
            new DateTimeOffset(2024, 01, 02, 03, 04, 05, TimeSpan.Zero));

        var tool = Ls.TryParse(BuildInvocation(
            "ls",
            "-lt",
            "--time-style=+%Y-%m-%d %H:%M:%S",
            "/file.txt"));
        Assert.NotNull(tool);

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(
            "-rwxrwxrwx 4 2024-01-02 03:04:05 /file.txt\n",
            fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Ls_TimeStyleWeekNumbersUseGnuSemantics()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile(
            "/file.txt",
            "data",
            new DateTimeOffset(2024, 01, 01, 03, 04, 05, TimeSpan.Zero));

        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation(
            "ls",
            "-l",
            "--time-style=+%Y %U %W",
            "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(
            "-rwxrwxrwx 4 2024 00 01 /file.txt\n",
            fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Ls_TimeStyleLongIsoFormatsLongOutput()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile(
            "/file.txt",
            "data",
            new DateTimeOffset(2024, 01, 02, 03, 04, 05, TimeSpan.Zero));

        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation(
            "ls",
            "-l",
            "--time-style=long-iso",
            "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(
            "-rwxrwxrwx 4 2024-01-02 03:04 /file.txt\n",
            fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-l", "--time-style=full-iso")]
    [InlineData("--full-time")]
    [InlineData("-lah", "--full-time")]
    [InlineData("--full-time", "-l")]
    [InlineData("--full-time", "--full-time")]
    public async Task Ls_TimeStyleFullIsoFormatsNanosecondsAndOffset(params string[] options)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile(
            "/file.txt",
            "data",
            new DateTimeOffset(2024, 01, 02, 03, 04, 05, TimeSpan.FromHours(2)).AddTicks(1234567));

        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation(
            "ls",
            [.. options, "/file.txt"])));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(
            "-rwxrwxrwx 4 2024-01-02 03:04:05.123456700 +0200 /file.txt\n",
            fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("2024-01-02 03:04", "--full-time", "--time-style=long-iso")]
    [InlineData("2024-01-02 03:04", "--full-time", "--time-style", "long-iso")]
    [InlineData("2024-01-02 03:04:05.123456700 +0200", "--time-style=long-iso", "--full-time")]
    [InlineData("2024-01-02 03:04:05.123456700 +0200", "--time-style", "long-iso", "--full-time")]
    [InlineData("2024-01-02 03:04:05.123456700 +0200", "--time-style=invalid", "--full-time")]
    [InlineData("2024-01-02 03:04:05.123456700 +0200", "--full-time", "--time-style=long-iso", "--full-time")]
    public async Task Ls_FullTimeAndExplicitTimeStyleUseLastOption(string expectedTimestamp, params string[] options)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "data",
            new DateTimeOffset(2024, 01, 02, 03, 04, 05, TimeSpan.FromHours(2)).AddTicks(1234567));
        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", [.. options, "/file.txt"])));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal($"-rwxrwxrwx 4 {expectedTimestamp} /file.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("ls: invalid time style 'invalid'\n", "--full-time", "--time-style=invalid")]
    [InlineData("ls: option `--full-time` does not accept a value\n", "--full-time=yes")]
    [InlineData("ls: option `--time-style` expects a value\n", "--time-style", "--full-time")]
    public async Task Ls_FullTimePreservesOptionErrors(string expectedError, params string[] options)
    {
        var fileSystem = new MockFileSystem();
        var tool = Ls.TryParse(BuildInvocation("ls", [.. options, "/missing"]));
        Assert.NotNull(tool);

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(expectedError, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Ls_TimeStyleIsoUsesRecentAndNonRecentFormats()
    {
        var recent = DateTimeOffset.UtcNow.AddDays(-1);
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile(
            "/old.txt",
            "old",
            new DateTimeOffset(2024, 01, 02, 03, 04, 05, TimeSpan.Zero));
        fileSystem.AddFile("/recent.txt", "recent", recent);

        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation(
            "ls",
            "-l",
            "--time-style=iso",
            "/old.txt",
            "/recent.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(
            "-rwxrwxrwx 3 2024-01-02  /old.txt\n" +
            $"-rwxrwxrwx 6 {recent.ToString("MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)} /recent.txt\n",
            fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Ls_TimeStylePlusDirectiveFormatsDefaultDate()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile(
            "/file.txt",
            "data",
            new DateTimeOffset(2024, 01, 02, 03, 04, 05, TimeSpan.Zero));

        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation(
            "ls",
            "-l",
            "--time-style=+%+",
            "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(
            "-rwxrwxrwx 4 Tue Jan  2 03:04:05 UTC 2024 /file.txt\n",
            fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Ls_TimeStyleNoPaddingKeepsZeroFields()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile(
            "/file.txt",
            "data",
            new DateTimeOffset(2024, 01, 02, 00, 00, 00, TimeSpan.Zero));

        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation(
            "ls",
            "-l",
            "--time-style=+%-H:%-M:%-S",
            "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(
            "-rwxrwxrwx 4 0:0:0 /file.txt\n",
            fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Ls_TimeStyleRejectsUnsupportedFormatDirective()
    {
        var fileSystem = new MockFileSystem();

        var tool = Ls.TryParse(BuildInvocation("ls", "-l", "--time-style=+%Q", "/file.txt"));
        Assert.NotNull(tool);

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Equal("", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(
            "ls: '%Q' is not supported on this system.\n",
            fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Ls_RecursiveListsSubdirectories()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/dir");
        fileSystem.AddFile("/dir/file.txt", "data");

        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", "-R", "/")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Contains("/:\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("dir:\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("file.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Ls_ResolvesRelativePathsUsingWorkingDirectory()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/work/victor", "data");

        var currentDirectory = new ShellPath("/work");
        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", currentDirectory, "victor")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("victor\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    /// <summary>
    /// Builds a command invocation with UTF-8 encoded arguments for tool tests.
    /// </summary>
    private static CommandInvocation BuildInvocation(string command, params string[] arguments)
    {
        var argumentBytes = new List<string>(arguments.Length);
        for (var index = 0; index < arguments.Length; index++)
        {
            argumentBytes.Add(arguments[index]);
        }

        return new CommandInvocation(command, argumentBytes.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
    }

    private static CommandInvocation BuildInvocation(
        string command,
        ShellPath currentDirectory,
        params string[] arguments)
    {
        var argumentBytes = new List<string>(arguments.Length);
        for (var index = 0; index < arguments.Length; index++)
        {
            argumentBytes.Add(arguments[index]);
        }

        return new CommandInvocation(command, argumentBytes.Select(ShellValue.FromText).ToArray(), currentDirectory, [], stdIn: null, stdOut: null, stdErr: null);
    }

    /// <summary>
    /// Passes through a string value for test inputs.
    /// </summary>
    private static string Utf8(string value) => value;
}
