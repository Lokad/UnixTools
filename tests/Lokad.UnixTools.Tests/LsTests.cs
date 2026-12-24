using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed partial class LsTests
{
    [Theory]
    [InlineData("--sort=v --format=sing --color=ne --indicator-style=sl", "a2\na10/\n")]
    [InlineData("--sort=si --sort=v --color=n", "a2\na10\n")]
    [InlineData("--sort=v --sort=name", "a10\na2\n")]
    [InlineData("--format=ve", null)]
    [InlineData("--sort=n", null)]
    [InlineData("--sort=bad --sort=name", null)]
    [InlineData("--sort=", null)]
    [InlineData("--color=a --color=always", null)]
    public async Task ValidateEveryValuePrefix(string options, string? output)
    {
        var host = new MockFileSystem();
        host.AddFile("/a2", "data");
        host.AddDirectory("/a10");
        var tool = Ls.TryParse(BuildInvocation("ls", options.Split(' ')));
        Assert.NotNull(tool);
        Assert.Equal(output == null ? 1 : 0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output ?? "", host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-1", "\n")]
    [InlineData("--zero", "\0")]
    public async Task SingleColumnOutputSpansBuffersAndOrdersLateEntries(string option, string end)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Directory, default));
        var names = Enumerable.Range(0, 5000).Select(i => $"report {i:D5}.txt").ToArray();
        host.EnqueueDirectoryEntries(names.Skip(1).Append(names[0])
            .Select(name => new DirectoryEntry(name, FilePathKind.File)).ToArray());
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", option, "reports")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.All(host.Appends, item => Assert.Equal(FileDescriptor.StdOut, item.Descriptor));
        Assert.Equal(string.Join(end, names) + end, string.Concat(host.Appends.Select(item => Utf8Text.Decode(item.Content))));
    }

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
        Assert.Equal("-rwxrwxrwx 4 kept\n---------- 0 gone\n"u8.ToArray(), output.Content);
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

    [Theory]
    [InlineData("-G -G", "a\n")]
    [InlineData("--no-group -1", "a\n")]
    [InlineData("-1G", "a\n")]
    [InlineData("-lG", "-rwxrwxrwx 4 a\n")]
    [InlineData("-G -l --no-group", "-rwxrwxrwx 4 a\n")]
    public async Task SuppressingGroupPreservesLayout(string options, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "data");
        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", [.. options.Split(' '), "a"])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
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

        Assert.Equal("-rwxrwxrwx 2.0K /file.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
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

        Assert.Equal("/b.sample\n\n/dir:\na.sample\n", fileSystem.GetOutput(FileDescriptor.StdOut));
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
    public async Task Ls_RecentIntervalExcludesBothEndpoints()
    {
        var clock = new DateTestClock { Now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero) };
        var cutoff = clock.Now.AddSeconds(-15_778_476);
        var host = new MockFileSystem();
        host.AddFile("/d/a", "a", cutoff);
        host.AddFile("/d/b", "b", cutoff.AddTicks(1));
        host.AddFile("/d/c", "c", clock.Now.AddTicks(-1));
        host.AddFile("/d/d", "d", clock.Now);
        host.AddFile("/d/e", "e", clock.Now.AddTicks(1));
        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", "-l", "--time-style=+old\nrecent", "/d")));
        Assert.Equal(0, await tool.ExecuteAsync(host, clock, CancellationToken.None));
        Assert.Equal(1, clock.Reads);
        Assert.Equal("-rwxrwxrwx 1 old a\n-rwxrwxrwx 1 recent b\n-rwxrwxrwx 1 recent c\n" +
            "-rwxrwxrwx 1 old d\n-rwxrwxrwx 1 old e\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Ls_TimeStyleIsoUsesRecentAndNonRecentFormats()
    {
        var clock = new DateTestClock { Now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero) };
        var recent = clock.Now.AddDays(-1);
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
        var exitCode = await tool.ExecuteAsync(fileSystem, clock, CancellationToken.None);
        Assert.Equal(1, clock.Reads);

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
}
