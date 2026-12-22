using System.IO.Compression;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class ZipUpdateTests
{
    [Theory]
    [InlineData("-du")]
    [InlineData("-qdu")]
    [InlineData("-duq")]
    [InlineData("-dudu")]
    [InlineData("-du -dd")]
    [InlineData("--display-usize")]
    [InlineData("-dd")]
    [InlineData("-qdd")]
    [InlineData("-ddq")]
    [InlineData("-dd -dd")]
    [InlineData("-dddd")]
    [InlineData("-MMdd")]
    [InlineData("-ddMM")]
    [InlineData("--display-dots")]
    [InlineData("-dd -xneverdd")]
    [InlineData("-dd -xdd")]
    [InlineData("-dd -xdd--delete")]
    public async Task DisplayOptionsReplaceSourceWithoutDeletingOtherMembers(string flags)
    {
        var host = new MockFileSystem();
        host.AddFile("/t.zip", ExistingArchive());
        host.AddFile("/a", "new a");
        Assert.Equal(0, await RunAsync(host, [.. flags.Split(' '), "t.zip", "a"]));
        using var updated = new ZipArchive(new MemoryStream(host.ReadFileBytes("/t.zip")));
        Assert.Equal(["a", "d/b.txt", "d/c.txt"], updated.Entries.Select(e => e.FullName));
        using var reader = new StreamReader(await updated.Entries[0].OpenAsync(CancellationToken.None));
        Assert.Equal("new a", await reader.ReadToEndAsync());
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-dd", "t.zip", ".\n", "")]
    [InlineData("-dd", "-", "", ".\n")]
    [InlineData("-ddq", "t.zip", "", "")]
    [InlineData("-dd-", "t.zip", "", "")]
    [InlineData("--display-dots", "t.zip", ".\n", "")]
    public async Task ProgressIsPerMemberAndNeverMixedIntoTheArchive(string flags, string archive, string stdout, string stderr)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", new byte[10 * 1024 * 1024]);
        host.AddFile("/b", "b");
        var tool = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", [flags, archive, "a", "b"])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        var contents = archive == "-" ? host.GetOutputBytes(FileDescriptor.StdOut) : host.ReadFileBytes("/t.zip");
        using var zip = new ZipArchive(new MemoryStream(contents));
        Assert.Equal([10L * 1024 * 1024, 1L], zip.Entries.Select(entry => entry.Length));
        if (archive != "-")
            Assert.Equal(stdout, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(stderr, host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-du", "updating: a (4)\n  adding: b (1.4K)\n")]
    [InlineData("--display-usize", "updating: a (4)\n  adding: b (1.4K)\n")]
    [InlineData("-du -du", "updating: a (4)\n  adding: b (1.4K)\n")]
    [InlineData("-du -du-", "")]
    [InlineData("--display-usize- -du", "updating: a (4)\n  adding: b (1.4K)\n")]
    [InlineData("-du -du- -du", "updating: a (4)\n  adding: b (1.4K)\n")]
    [InlineData("-du -d", "deleting: a (5)\n")]
    [InlineData("-duq", "")]
    public async Task DisplaySizeTracksMemberActionsWithoutReopeningPayloads(string flags, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/t.zip", ExistingArchive());
        host.AddFile("/a", "new\n");
        host.AddFile("/b", new byte[1524]);
        var tool = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip",
            [.. flags.Split(' '), "t.zip", "a", "b"])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task FailedDotWritePreventsUpdateAndReleasesStagingFile()
    {
        var host = new MockFileSystem();
        var original = ExistingArchive();
        host.AddFile("/t.zip", original);
        host.AddFile("/a", new byte[10 * 1024 * 1024]);
        host.BeforeAppend = (descriptor, _, _) =>
            host.AppendError = descriptor == FileDescriptor.StdOut ? new OperationError("progress failed\n") : null;
        var tool = Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", ["-dd", "t.zip", "a"])));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(original, host.ReadFileBytes("/t.zip"));
        Assert.False(host.FileExists("/t.zip.zip-tmp"));
        Assert.Contains("progress failed", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-dud t.zip a", "d/b.txt,d/c.txt")]
    [InlineData("-du -d t.zip a", "d/b.txt,d/c.txt")]
    [InlineData("-ddd t.zip a", "d/b.txt,d/c.txt")]
    [InlineData("-d -dd t.zip a", "d/b.txt,d/c.txt")]
    [InlineData("-dd -d t.zip a", "d/b.txt,d/c.txt")]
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
    [InlineData("-d -u t.zip a")]
    [InlineData("-ud t.zip a")]
    [InlineData("-dMMu t.zip a")]
    [InlineData("-du--delete t.zip a")]
    [InlineData("-dMMd t.zip a")]
    [InlineData("-dd--delete t.zip a")]
    [InlineData("-MM-delete t.zip a")]
    [InlineData("-dd-- t.zip a")]
    [InlineData("-ddd -d t.zip a")]
    [InlineData("-d -dd -d t.zip a")]
    [InlineData("-uf t.zip a")]
    [InlineData("-ff t.zip a")]
    [InlineData("-u --update t.zip a")]
    [InlineData("--freshen --delete t.zip a")]
    [InlineData("-f - a")]
    [InlineData("-u - a")]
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

    private static readonly DateTimeOffset Stored = new(2025, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("-u t a d/b.txt d/c.txt added", true, true, true)]
    [InlineData("--freshen t a d/b.txt d/c.txt added", true, true, false)]
    [InlineData("-f t", true, true, false)]
    [InlineData("--update t", true, true, false)]
    [InlineData("-u t -i d/*", false, true, false)]
    [InlineData("-u t d/* added", false, true, true)]
    [InlineData("-f t a d/* -x d/b.txt", true, false, false)]
    public async Task OnlyNewerSourcesReplaceEntriesInTheirOriginalPositions(string args, bool updateA, bool updateB, bool add)
    {
        var host = new MockFileSystem();
        host.AddFile("/t.zip", ExistingArchive());
        host.AddFile("/a", "new a", Stored.AddSeconds(1));
        host.AddFile("/d/b.txt", "new b", Stored.AddDays(1));
        host.AddFile("/d/c.txt", "older", Stored.AddSeconds(-2));
        host.AddFile("/added", "addition", Stored);
        Assert.Equal(0, await RunAsync(host, args.Split(' ')));
        using var updated = new ZipArchive(new MemoryStream(host.ReadFileBytes("/t.zip")));
        Assert.Equal(add ? ["a", "d/b.txt", "d/c.txt", "added"] : new[] { "a", "d/b.txt", "d/c.txt" },
            updated.Entries.Select(e => e.FullName));
        var contents = new List<string>();
        foreach (var member in updated.Entries)
        {
            using var reader = new StreamReader(await member.OpenAsync(CancellationToken.None));
            contents.Add(await reader.ReadToEndAsync());
        }
        Assert.Equal(updateA ? "new a" : "old a", contents[0]);
        Assert.Equal(updateB ? "new b" : "old d/b.txt", contents[1]);
        Assert.Equal("old d/c.txt", contents[2]);
        if (add)
            Assert.Equal("addition", contents[3]);
        if (updateA)
            Assert.Equal(Stored.AddSeconds(2).DateTime, updated.Entries[0].LastWriteTime.DateTime);
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.False(host.FileExists("/t.zip.zip-tmp"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-f t added")]
    [InlineData("-f t a")]
    [InlineData("-u t a")]
    [InlineData("-u t")]
    [InlineData("-f missing a")]
    [InlineData("-u missing")]
    public async Task NothingNewerDoesNotReplaceAnyArchive(string args)
    {
        var host = new MockFileSystem();
        var original = ExistingArchive();
        host.AddFile("/t.zip", original);
        host.AddFile("/a", "changed size", Stored);
        host.AddFile("/added", "new", Stored.AddDays(1));
        host.BeforeWritableOpen = path => Assert.Equal("/t.zip", path.Path);
        Assert.Equal(12, await RunAsync(host, args.Split(' ')));
        Assert.Equal(original, host.ReadFileBytes("/t.zip"));
        Assert.False(host.FileExists("/missing.zip"));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task UpdateCanCreateAnArchiveAndRepeatingItWithTheSameSourceIsANoOp()
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "new", Stored.AddSeconds(1));
        Assert.Equal(0, await RunAsync(host, "-u", "new", "a"));
        var original = host.ReadFileBytes("/new.zip");
        Assert.Equal(12, await RunAsync(host, "-u", "new", "a"));
        Assert.Equal(original, host.ReadFileBytes("/new.zip"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task AnImplicitUpdateRejectsTraversalBeforeResolvingAnyMember()
    {
        var host = new MockFileSystem();
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        {
            archive.CreateEntry("ordinary");
            archive.CreateEntry("../outside");
        }
        var original = buffer.ToArray();
        host.AddFile("/t.zip", original);
        Assert.Equal(1, await RunAsync(host, "-f", "t.zip"));
        Assert.Equal(original, host.ReadFileBytes("/t.zip"));
        Assert.Equal("/t.zip", Assert.Single(Assert.Single(host.ResolutionBatches)).Path);
        Assert.Contains("unsafe member", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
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
    public async Task LaterArchiveReplacementSurvivesAStaleUpdate()
    {
        var host = new MockFileSystem();
        host.AddFile("/t.zip", ExistingArchive());
        host.AddFile("/b", "new");
        FileDescriptor? staging = null;
        host.BeforeAppend = (descriptor, _, _) => staging ??= descriptor;
        host.AfterDescriptorClose = descriptor =>
        {
            if (descriptor == staging)
                host.AddFile("/t.zip", "later archive");
            return null;
        };
        host.BeforeFileTransfer = _ => Assert.Fail("Unexpected rename");

        Assert.Equal(1, await RunAsync(host, "t.zip", "b"));
        Assert.Equal("later archive", host.ReadFile("/t.zip"));
        Assert.False(host.FileExists("/t.zip.zip-tmp"));
        Assert.Contains("changed", host.GetOutput(FileDescriptor.StdErr));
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
                var entry = archive.CreateEntry(name);
                entry.LastWriteTime = Stored;
                using var output = entry.Open();
                output.Write(System.Text.Encoding.UTF8.GetBytes("old " + name));
            }
        }
        return buffer.ToArray();
    }

    private static Task<int> RunAsync(IShellHost host, params string[] args) =>
        Assert.IsType<Zip>(Zip.TryParse(ZipTestHelpers.Invocation("zip", ["-q", ..args])))
            .ExecuteAsync(host, CancellationToken.None);
}
