using System.IO.Compression;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class ZipUpdateTests
{
    [Theory]
    [InlineData("-d t.zip a", "d/b.txt,d/c.txt")]
    [InlineData("--delete t.zip ./a missing", "d/b.txt,d/c.txt")]
    [InlineData("-d t.zip d/*", "a")]
    [InlineData("-d t.zip * -x a", "a")]
    [InlineData("-d t.zip * -i *.txt", "a")]
    [InlineData("-d@ t.zip", "d/b.txt")]
    [InlineData("-d t.zip *", "")]
    public async Task DeleteMatchesArchiveNamesWithoutNeedingSourceFiles(string arguments, string remaining)
    {
        var host = new MockFileSystem();
        host.AddFile("/t.zip", ExistingArchive());
        host.SetStandardInput("a\nd/c.txt\n");
        Assert.Equal(0, await RunAsync(host, arguments.Split(' ')));
        using var updated = new ZipArchive(new MemoryStream(host.ReadFileBytes("/t.zip")));
        Assert.Equal(remaining, string.Join(",", updated.Entries.Select(e => e.FullName)));
        foreach (var member in updated.Entries)
        {
            using var reader = new StreamReader(await member.OpenAsync(CancellationToken.None));
            Assert.Equal("old " + member.FullName, await reader.ReadToEndAsync());
        }
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.False(host.FileExists("/t.zip.zip-tmp"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-d t.zip missing", 12)]
    [InlineData("-d t.zip", 12)]
    [InlineData("-d missing.zip a", 12)]
    [InlineData("-dMM t.zip a missing", 18)]
    [InlineData("-d t.zip a -x a", 12)]
    public async Task UnmatchedDeleteDoesNotOpenAnyOutput(string arguments, int status)
    {
        var host = new MockFileSystem();
        var original = ExistingArchive();
        host.AddFile("/t.zip", original);
        host.BeforeWritableOpen = _ => Assert.Fail("Unexpected output open");
        Assert.Equal(status, await RunAsync(host, arguments.Split(' ')));
        Assert.Equal(original, host.ReadFileBytes("/t.zip"));
        Assert.False(host.FileExists("/missing.zip"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-d -d t.zip a")]
    [InlineData("--delete --delete t.zip a")]
    [InlineData("-d - a")]
    public async Task InvalidArchiveActionsAreRejectedBeforeOpeningAnything(string arguments)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Error>(Zip.TryParse(ZipTestHelpers.Invocation("zip", arguments.Split(' '))));
        Assert.Equal(16, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(FileDescriptor.StdErr, Assert.Single(host.Appends).Descriptor);
        Assert.Empty(host.ResolutionBatches);
    }

    [Theory]
    [InlineData(true, "missing")]
    [InlineData(false, "b")]
    public async Task FailedInputOrInvalidArchiveNeverDestroysTheExistingFile(bool valid, string source)
    {
        var host = new MockFileSystem();
        var original = valid ? ExistingArchive() : "not an archive"u8.ToArray();
        host.AddFile("/t.zip", original);
        host.AddFile("/b", "B");

        Assert.NotEqual(0, await RunAsync(host, "t.zip", source));
        Assert.Equal(original, host.ReadFileBytes("/t.zip"));
        Assert.NotEmpty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task MissingOperandDoesNotSuppressOtherUpdates()
    {
        var host = new MockFileSystem();
        host.AddFile("/t.zip", ExistingArchive());
        host.AddFile("/a", "new");
        host.AddFile("/b", "added");
        Assert.Equal(0, await RunAsync(host, "t.zip", "a", "missing", "b"));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
        using var updated = new ZipArchive(new MemoryStream(host.ReadFileBytes("/t.zip")));
        Assert.Equal(["a", "d/b.txt", "d/c.txt", "b"], updated.Entries.Select(e => e.FullName));
        var contents = new List<string>();
        foreach (var member in updated.Entries)
        {
            using var reader = new StreamReader(await member.OpenAsync(CancellationToken.None));
            contents.Add(await reader.ReadToEndAsync());
        }
        Assert.Equal(["new", "old d/b.txt", "old d/c.txt", "added"], contents);
    }

    [Theory]
    [InlineData("-MM t.zip a missing b", 18)]
    [InlineData("-j t.zip a d/a", 16)]
    [InlineData("t.zip a bad b", 1)]
    public async Task AmbiguousOrFailedUpdatePreservesOriginalBytes(string arguments, int status)
    {
        var host = new MockFileSystem();
        var original = ExistingArchive();
        host.AddFile("/t.zip", original);
        host.AddFile("/a", "first");
        host.AddFile("/d/a", "second");
        host.AddFile("/b", "added");
        host.AddReadOpenError("/bad", "unavailable\n");
        Assert.Equal(status, await RunAsync(host, arguments.Split(' ')));
        Assert.Equal(original, host.ReadFileBytes("/t.zip"));
        Assert.False(host.FileExists("/t.zip.zip-tmp"));
        Assert.NotEmpty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task LateArrivalIsNeverTruncated()
    {
        var host = new MockFileSystem();
        host.AddFile("/b", "B");
        host.BeforeWritableOpen = path =>
        {
            if (path.Path == "/t.zip")
                host.AddFile("/t.zip", "late arrival");
        };

        Assert.NotEqual(0, await RunAsync(host, "t.zip", "b"));
        Assert.Equal("late arrival", host.ReadFile("/t.zip"));
        Assert.NotEmpty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task ReplacesInOriginalPositionAndAppendsNewMembers()
    {
        var host = new MockFileSystem();
        host.AddFile("/t.zip", ExistingArchive());
        host.AddFile("/d/b.txt", "replacement");
        host.AddFile("/b", "new");
        host.AddFile("/t.zip.zip-tmp", "occupied");
        host.RenameEntryError = (_, target, _) =>
        {
            Assert.Equal("/t.zip", target.Path);
            Assert.Equal(0, host.OpenFileCount);
            return null;
        };

        Assert.Equal(0, await RunAsync(host, "t.zip", "b", "d/b.txt"));
        using var updated = new ZipArchive(new MemoryStream(host.ReadFileBytes("/t.zip")), ZipArchiveMode.Read);
        Assert.Equal(["a", "d/b.txt", "d/c.txt", "b"], updated.Entries.Select(e => e.FullName));
        var contents = new List<string>();
        foreach (var member in updated.Entries)
        {
            using var reader = new StreamReader(await member.OpenAsync(CancellationToken.None));
            contents.Add(await reader.ReadToEndAsync());
        }
        Assert.Equal(["old a", "replacement", "old d/c.txt", "new"], contents);
        Assert.Equal("occupied", host.ReadFile("/t.zip.zip-tmp"));
        Assert.False(host.FileExists("/t.zip.zip-tmp.1"));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WriteOrRenameFailureLeavesNoStagingFile(bool failWrite)
    {
        var host = new MockFileSystem { FailOpenFileAppends = failWrite };
        var original = ExistingArchive();
        host.AddFile("/t.zip", original);
        host.AddFile("/b", "new");
        host.RenameEntryError = (_, _, _) => new FileTransferError(
            new OperationError("rename denied\n"), FileTransferOperand.Destination);

        Assert.Equal(1, await RunAsync(host, "t.zip", "b"));
        Assert.Equal(original, host.ReadFileBytes("/t.zip"));
        Assert.False(host.FileExists("/t.zip.zip-tmp"));
        Assert.Equal(0, host.OpenFileCount);
        Assert.NotEmpty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task CorruptRetainedMemberCannotBeRepackagedAsValid()
    {
        var host = new MockFileSystem();
        var original = ZipTestHelpers.BadCrcArchive();
        host.AddFile("/t.zip", original);
        host.AddFile("/b", "new");

        Assert.Equal(1, await RunAsync(host, "t.zip", "b"));
        Assert.Equal(original, host.ReadFileBytes("/t.zip"));
        Assert.False(host.FileExists("/t.zip.zip-tmp"));
        Assert.Contains("CRC", host.GetOutput(FileDescriptor.StdErr), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BothArchiveDescriptorsMustCloseBeforeRename(bool originalFails)
    {
        var host = new MockFileSystem();
        var original = ExistingArchive();
        host.AddFile("/t.zip", original);
        host.AddFile("/b", "new");
        FileDescriptor? source = null;
        FileDescriptor? destination = null;
        host.BeforeDescriptorRead = descriptor => source ??= descriptor;
        host.BeforeAppend = (descriptor, _, _) => destination ??= descriptor;
        host.AfterDescriptorClose = descriptor => descriptor == (originalFails ? source : destination)
            ? new OperationError("close failed\n") : null;
        host.RenameEntryError = (_, _, _) => throw new InvalidOperationException("Unexpected rename");

        Assert.Equal(1, await RunAsync(host, "t.zip", "b"));
        Assert.Equal(original, host.ReadFileBytes("/t.zip"));
        Assert.False(host.FileExists("/t.zip.zip-tmp"));
        Assert.Contains("close failed", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task CancellationDiscardsStagingFile()
    {
        using var cancellation = new CancellationTokenSource();
        var host = new MockFileSystem();
        var original = ExistingArchive();
        host.AddFile("/t.zip", original);
        host.AddFile("/b", "new");
        host.BeforeAppend = (_, _, _) => cancellation.Cancel();
        var command = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "t.zip", "b")));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => command.ExecuteAsync(host, cancellation.Token));
        Assert.Equal(original, host.ReadFileBytes("/t.zip"));
        Assert.False(host.FileExists("/t.zip.zip-tmp"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(".txt")]
    [InlineData(".blocked")]
    public async Task PolicyAppliesToRetainedAndNewMembers(string rejected)
    {
        var host = new MockFileSystem();
        var original = ExistingArchive();
        host.AddFile("/t.zip", original);
        host.AddFile("/b.blocked", "new");
        var options = new UnixToolOptions([rejected], new Dictionary<string, string>());
        var command = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", "t.zip", "b.blocked"), options));

        Assert.Equal(1, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(original, host.ReadFileBytes("/t.zip"));
        Assert.False(host.FileExists("/t.zip.zip-tmp"));
        Assert.Contains("excluded from archive", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    private static byte[] ExistingArchive()
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        {
            foreach (var name in new[] { "a", "d/b.txt", "d/c.txt" })
            {
                using var output = archive.CreateEntry(name).Open();
                output.Write(System.Text.Encoding.UTF8.GetBytes("old " + name));
            }
        }
        return buffer.ToArray();
    }

    private static Task<int> RunAsync(IShellHost host, params string[] args) =>
        Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", ["-q", ..args])))
            .ExecuteAsync(host, CancellationToken.None);
}
