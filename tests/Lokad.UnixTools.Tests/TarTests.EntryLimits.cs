using System;
using System.Formats.Tar;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed partial class TarTests
{
    [Theory]
    [InlineData(10_000, "-tf")]
    [InlineData(10_001, "-tf")]
    [InlineData(10_000, "-xf")]
    [InlineData(10_001, "-xf")]
    [InlineData(10_000, "-tzf")]
    [InlineData(10_001, "-tzf")]
    [InlineData(10_000, "-xzf")]
    [InlineData(10_001, "-xzf")]
    public async Task Tar_AcceptsEntriesWithinTheSharedBudget(int count, string options)
    {
        var host = new MockFileSystem();
        host.AddFile("/archive.tar", await CreateEntryCountArchiveAsync(count, options.Contains('z')));
        var command = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", options, "/archive.tar")));

        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        if (options.Contains('t'))
        {
            var output = host.GetOutput(FileDescriptor.StdOut);
            Assert.Equal(count, output.Count(character => character == '\n'));
            Assert.StartsWith("entry0\n", output);
            Assert.EndsWith($"entry{count - 1}\n", output);
        }
        else
        {
            Assert.Equal("p", host.ReadFile("/entry0"));
            Assert.Equal("p", host.ReadFile("/entry9999"));
            Assert.Equal(count > 10_000, host.FileExists("/entry10000"));
            Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        }
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-tf", false)]
    [InlineData("-xf", true)]
    [InlineData("-tzf", true)]
    [InlineData("-xzf", false)]
    public async Task Tar_EntryLimitCountsSkippedMembersAndUsesInvocationStderr(string options, bool stdin)
    {
        var archive = await CreateEntryCountArchiveAsync(10_001, options.Contains('z'));
        const long MemoryBudgetBytes = 1024 * 1024;
        var host = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(MemoryBudgetBytes) };
        if (stdin)
            host.SetStandardInputBytes(archive);
        else
            host.AddFile("/archive.tar", archive);
        var stderr = new FileDescriptor(9);
        var command = Assert.IsType<Tar>(Tar.TryParse(new CommandInvocation(
            "tar", [ShellValue.FromText(options), ShellValue.FromText(stdin ? "-" : "/archive.tar"), ShellValue.FromText("unselected")], currentDirectory: ShellPath.Root, [],
            FileDescriptor.StdIn, FileDescriptor.StdOut, stderr)));

        Assert.Equal(1, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("tar: shared memory budget exhausted\n", host.GetOutput(stderr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.False(host.FileExists("/entry0"));
        Assert.Equal(0, host.OpenFileCount);
        if (stdin)
            Assert.False((await host.ReadBytesAsync(FileDescriptor.StdIn, new byte[1], CancellationToken.None)).IsError);
    }

    [Theory]
    [InlineData(TarEntryType.Directory)]
    [InlineData(TarEntryType.RegularFile)]
    public async Task Tar_EntryLimitCountsEmptyAndRepeatedMembers(TarEntryType type)
    {
        var entries = Enumerable.Repeat<TarEntry>(new UstarTarEntry(type, "repeat"), 10_001).ToArray();
        const long MemoryBudgetBytes = 1024 * 1024;
        var host = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(MemoryBudgetBytes) };
        host.AddFile("/archive.tar", await CreateArchiveAsync(entries));
        var command = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-tf", "/archive.tar", "unselected")));

        Assert.Equal(1, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("shared memory budget exhausted", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(TarEntryFormat.Pax)]
    [InlineData(TarEntryFormat.Gnu)]
    public async Task Tar_ExtensionRecordsDoNotCountAsSeparateMembers(TarEntryFormat format)
    {
        // Force a PAX/GNU extension record for each ordinary entry.
        var name = new string('a', 120);
        TarEntry entry = format == TarEntryFormat.Pax
            ? new PaxTarEntry(TarEntryType.RegularFile, name)
            : new GnuTarEntry(TarEntryType.RegularFile, name);
        var host = new MockFileSystem();
        host.AddFile("/archive.tar", await CreateArchiveAsync(Enumerable.Repeat(entry, 10_000).ToArray()));
        var command = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-tf", "/archive.tar", "unselected")));

        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(9_999, 0)]
    [InlineData(10_000, 0)]
    public async Task Tar_GlobalPaxEntryCountsTowardLimit(int fileCount, int expectedStatus)
    {
        TarEntry[] entries = [
            new PaxGlobalExtendedAttributesTarEntry([new("comment", "global")]),
            ..Enumerable.Repeat<TarEntry>(new PaxTarEntry(TarEntryType.RegularFile, "empty"), fileCount)
        ];
        var host = new MockFileSystem();
        host.AddFile("/archive.tar", await CreateArchiveAsync(entries));
        var command = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-tf", "/archive.tar", "unselected")));

        Assert.Equal(expectedStatus, await command.ExecuteAsync(host, CancellationToken.None));
        if (expectedStatus == 0)
            Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        else
            Assert.Contains("shared memory budget exhausted", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Tar_EntryCountResetsOnEachExecution()
    {
        var host = new MockFileSystem();
        host.AddFile("/archive.tar", await CreateEntryCountArchiveAsync(10_000, false));
        var command = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-tf", "/archive.tar", "unselected")));

        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    private static async Task<byte[]> CreateEntryCountArchiveAsync(int count, bool gzip)
    {
        var entries = Enumerable.Range(0, count).Select(index => new UstarTarEntry(TarEntryType.RegularFile, $"entry{index}")
        {
            DataStream = new MemoryStream("p"u8.ToArray(), writable: false)
        }).ToArray();
        var archive = await CreateArchiveAsync(entries);
        return gzip ? CompressArchive(archive) : archive;
    }
}
