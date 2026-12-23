using System.Formats.Tar;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed partial class TarTests
{
    [Theory]
    [InlineData("-uf t a", 0)]
    [InlineData("--delete -f t a missing", 2)]
    public async Task RewriteWithoutChangesNeverOpensStaging(string flags, int expected)
    {
        var host = new MockFileSystem
        {
            SupplyFileIdentities = true,
            BeforeWritableOpen = _ => Assert.Fail("Unexpected staging file"),
            BeforeFileTransfer = _ => Assert.Fail("Unexpected replacement"),
            FailOpenFileAppends = true
        };
        var original = await TimedArchiveAsync();
        host.AddFile("/t", original);
        host.AddFile("/a", "ignored", DateTimeOffset.FromUnixTimeSeconds(10));
        var lookup = new FilePathLookup(new ShellPath("/t"), FileLinkFollowing.NoFollow);
        var before = await host.GetPathInfoAsync(lookup, FilePathInfoRequest.Metadata, CancellationToken.None);
        long written = 0;
        host.BeforeAppend = (fd, bytes, _) =>
        {
            if (fd != FileDescriptor.StdErr)
                written += bytes.Length;
        };
        var tool = UnixToolRegistry.All.Factories["tar"](Invocation("tar", flags.Split(' ')));
        Assert.Equal(expected, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(0, written);
        Assert.Equal(original, host.ReadFileBytes("/t"));
        var after = await host.GetPathInfoAsync(lookup, FilePathInfoRequest.Metadata, CancellationToken.None);
        Assert.Equal(before.Metadata.Identity, after.Metadata.Identity);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdateOnlyReplaysTheCapturedPrefixWhenNeeded(bool changed)
    {
        var host = new MockFileSystem();
        const int length = 1024 * 1024;
        using var content = new MemoryStream(new byte[length]);
        var time = DateTimeOffset.FromUnixTimeSeconds(10);
        var original = await CreateArchiveAsync(new UstarTarEntry(TarEntryType.RegularFile, "a")
            { DataStream = content, ModificationTime = time });
        host.AddFile("/t", original);
        host.AddFile("/a", "new", time.AddSeconds(changed ? 1 : 0));
        var command = UnixToolRegistry.All.Factories["tar"](Invocation("tar", "-uf", "t", "a"));
        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(original.Length + (changed ? 512 + length + 3 : 0), host.ReadBytesConsumed);
        var bytes = host.ReadFileBytes("/t");
        Assert.True(bytes.AsSpan().StartsWith(original.AsSpan(0, length + 512)));
        using var reader = new TarReader(new MemoryStream(bytes));
        Assert.Equal(length, reader.GetNextEntry()?.Length);
        Assert.Equal(changed ? "a" : null, reader.GetNextEntry()?.Name);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-rf", false, false)]
    [InlineData("-uf", false, true)]
    [InlineData("-rf", true, true)]
    [InlineData("-uf", true, false)]
    public async Task MissingExplicitStagingNameFailsRewrite(string operation, bool list, bool numbered)
    {
        var host = new MockFileSystem();
        var original = await TimedArchiveAsync();
        host.AddFile("/t", original);
        host.AddFile("/extra", "next");
        if (numbered)
            host.AddFile("/t.tar-tmp", "reserved");
        var name = numbered ? "t.tar-tmp.1" : "t.tar-tmp";
        host.AddFile("/list", name + "\n");
        string[] operands = list ? ["-T", "list"] : [name];
        var tool = UnixToolRegistry.All.Factories["tar"](Invocation("tar", [operation, "t", "extra", ..operands]));
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains(name, host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(original, host.ReadFileBytes("/t"));
        Assert.False(host.FileExists("/" + name));
        Assert.False(host.FileExists("/t.tar-tmp.2"));
        if (numbered)
            Assert.Equal("reserved", host.ReadFile("/t.tar-tmp"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task ExistingInputWithStagingSuffixIsArchived()
    {
        var host = new MockFileSystem();
        host.AddFile("/t", await TimedArchiveAsync());
        host.AddFile("/t.tar-tmp", "data");
        var tool = UnixToolRegistry.All.Factories["tar"](Invocation("tar", "-rf", "t", "t.tar-tmp"));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("a=new,t.tar-tmp=data", ReadMembers(host.ReadFileBytes("/t")));
        Assert.Equal("data", host.ReadFile("/t.tar-tmp"));
        Assert.False(host.FileExists("/t.tar-tmp.1"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-rf t", 5, true)]
    [InlineData("rvf t", 10, true)]
    [InlineData("-rrf t --append", 11, true)]
    [InlineData("-uf t", 5, false)]
    [InlineData("-uf t --update", 10, false)]
    [InlineData("-uf t --update", 11, true)]
    public async Task AppendAndUpdatePreserveTheOriginalMember(string options, int seconds, bool append)
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = 17 };
        var original = await TimedArchiveAsync();
        host.AddFile("/t", original);
        host.AddFile("/a", "next", DateTimeOffset.FromUnixTimeSeconds(seconds));
        host.AddFile("/t.tar-tmp", "occupied");
        if (!append)
            host.BeforeFileTransfer = _ => Assert.Fail("Unchanged archive was replaced");
        var command = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", [.. options.Split(' '), "a"])));
        var result = await command.ExecuteAsync(host, CancellationToken.None);
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, result);
        var bytes = host.ReadFileBytes("/t");
        Assert.True(bytes.AsSpan().StartsWith(original.AsSpan(0, original.Length - 1024)));
        if (!append)
            Assert.Equal(original, bytes);
        Assert.Equal(append ? "a=new,a=next" : "a=new", ReadMembers(bytes));
        Assert.Equal(options.Contains('v') ? "a\n" : "", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("occupied", host.ReadFile("/t.tar-tmp"));
        Assert.False(host.FileExists("/t.tar-tmp.1"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("a a", "a=new,a=next")]
    [InlineData("-T list", "a=new,a=next")]
    [InlineData("./a", "a=new,./a=next")]
    [InlineData("-C d ./a", "a=new,./a=other")]
    [InlineData("-C d a", "a=new")]
    public async Task UpdateCreditsEachStoredSpellingOnce(string arguments, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/t", await TimedArchiveAsync());
        var time = DateTimeOffset.FromUnixTimeSeconds(10);
        host.AddFile("/a", "next", time);
        host.AddFile("/d/a", "other", time);
        host.AddFile("/list", "a\na\n");
        var tool = UnixToolRegistry.All.Factories["tar"](Invocation("tar", ["-uf", "t", ..arguments.Split(' ')]));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, ReadMembers(host.ReadFileBytes("/t")));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(5, 15, "a=,a=")]
    [InlineData(15, 5, "a=,a=,a=second")]
    [InlineData(10, 10, "a=,a=,a=second")]
    public async Task UpdateComparesDuplicateVersionsInArchiveOrder(int first, int second, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/t", await CreateArchiveAsync(
            new UstarTarEntry(TarEntryType.RegularFile, "a") { ModificationTime = DateTimeOffset.FromUnixTimeSeconds(first) },
            new UstarTarEntry(TarEntryType.RegularFile, "a") { ModificationTime = DateTimeOffset.FromUnixTimeSeconds(second) }));
        host.AddFile("/a", "first", DateTimeOffset.FromUnixTimeSeconds(3));
        host.AddFile("/d/a", "second", DateTimeOffset.FromUnixTimeSeconds(12));
        var tool = UnixToolRegistry.All.Factories["tar"](Invocation("tar", "-uf", "t", "a", "-C", "d", "a"));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, ReadMembers(host.ReadFileBytes("/t")));
    }

    [Fact]
    public async Task DeleteDistinguishesDotPrefixFromBareMember()
    {
        var host = new MockFileSystem();
        host.AddFile("/t", await CreateArchiveAsync(new UstarTarEntry(TarEntryType.RegularFile, "a"),
            new UstarTarEntry(TarEntryType.RegularFile, "./a")));
        var tool = UnixToolRegistry.All.Factories["tar"](Invocation("tar", "--delete", "-f", "t", "./a"));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("a=", ReadMembers(host.ReadFileBytes("/t")));
    }

    [Theory]
    [InlineData("--delete a", "b=B")]
    [InlineData("--delete --delete --occurrence=1 a", "b=B,a=C")]
    [InlineData("--delete --occurrence=2 a", "a=A,b=B")]
    [InlineData("--delete --wildcards ?", "")]
    [InlineData("--delete b", "a=A,a=C")]
    [InlineData("--delete", "a=A,b=B,a=C")]
    public async Task DeleteReusesOccurrenceAndMemberFiltering(string flags, string expected)
    {
        var host = new MockFileSystem();
        using var a = new MemoryStream("A"u8.ToArray());
        using var b = new MemoryStream("B"u8.ToArray());
        using var c = new MemoryStream("C"u8.ToArray());
        host.AddFile("/t", await CreateArchiveAsync(
            new PaxTarEntry(TarEntryType.RegularFile, "a") { DataStream = a },
            new UstarTarEntry(TarEntryType.RegularFile, "b") { DataStream = b },
            new PaxTarEntry(TarEntryType.RegularFile, "a") { DataStream = c }));
        var command = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", ["-f", "t", ..flags.Split(' ')])));
        var result = await command.ExecuteAsync(host, CancellationToken.None);
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, result);
        Assert.Equal(expected, ReadMembers(host.ReadFileBytes("/t")));
        Assert.False(host.FileExists("/t.tar-tmp"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("--append")]
    [InlineData("--update")]
    public async Task MissingArchiveIsCreatedExclusivelyFromGroupedSources(string operation)
    {
        var host = new MockFileSystem();
        host.AddFile("/d/a", "A");
        host.AddFile("/b", "B");
        var command = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-f", "t", operation, "b", "-C", "d", "a")));
        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("b=B,a=A", ReadMembers(host.ReadFileBytes("/t")));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(TarEntryFormat.Gnu)]
    [InlineData(TarEntryFormat.Pax)]
    public async Task AppendRetainsLongHeadersAndLargePayloadsExactly(TarEntryFormat format)
    {
        var host = new MockFileSystem();
        var name = new string('a', 150);
        using var content = new MemoryStream(Enumerable.Range(0, 100_001).Select(x => (byte)x).ToArray());
        TarEntry entry = format == TarEntryFormat.Pax
            ? new PaxTarEntry(TarEntryType.RegularFile, name, new Dictionary<string, string> { ["app.note"] = "keep" })
            : new GnuTarEntry(TarEntryType.RegularFile, name);
        entry.DataStream = content;
        var original = await CreateArchiveAsync(entry);
        host.AddFile("/t", original);
        host.AddFile("/b", "next");
        var command = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-rf", "t", "b")));
        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        var updated = host.ReadFileBytes("/t");
        Assert.True(updated.AsSpan().StartsWith(original.AsSpan(0, original.Length - 1024)));
        using var reader = new TarReader(new MemoryStream(updated));
        Assert.Equal(name, reader.GetNextEntry()?.Name);
        Assert.Equal("b", reader.GetNextEntry()?.Name);
        Assert.Null(reader.GetNextEntry());
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task RewriteRespectsTheStagingIdentityThroughClose(bool changed, bool failedClose)
    {
        var host = new MockFileSystem { SupplyFileIdentities = true };
        var original = await TimedArchiveAsync();
        host.AddFile("/t", original);
        host.AddFile("/b", "next");
        FileDescriptor? output = null;
        host.BeforeAppend = (descriptor, _, _) => output = descriptor;
        host.AfterDescriptorClose = descriptor =>
        {
            if (descriptor != output)
                return null;
            if (changed)
                host.AddFile("/t.tar-tmp", "other");
            return failedClose ? new OperationError("close failed\n") : null;
        };
        var tool = UnixToolRegistry.All.Factories["tar"](Invocation("tar", "-rf", "t", "b"));
        var result = await tool.ExecuteAsync(host, CancellationToken.None);
        if (changed)
        {
            Assert.NotEqual(0, result);
            Assert.Equal(original, host.ReadFileBytes("/t"));
            Assert.Equal("other", host.ReadFile("/t.tar-tmp"));
            Assert.NotEmpty(host.GetOutputBytes(FileDescriptor.StdErr));
        }
        else
        {
            Assert.Equal(0, result);
            Assert.Equal("a=new,b=next", ReadMembers(host.ReadFileBytes("/t")));
            Assert.False(host.FileExists("/t.tar-tmp"));
        }
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task FailedArchiveReadDoesNotPublishNewMembers()
    {
        var host = new MockFileSystem();
        var original = await TimedArchiveAsync();
        host.AddFile("/t", original);
        host.AddReadOpenError("/t", "denied\n");
        host.AddFile("/b", "extra");
        var command = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", "-rf", "t", "b")));
        Assert.NotEqual(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(original, host.ReadFileBytes("/t"));
        Assert.False(host.FileExists("/t.tar-tmp"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-rf - a")]
    [InlineData("--delete -f - a")]
    [InlineData("-ruf t a")]
    [InlineData("-uf t --delete a")]
    [InlineData("-rzf t a")]
    [InlineData("-rf t --occurrence=1 a")]
    [InlineData("-uf t -i a")]
    public void ConflictingOrStreamUpdatesAreRejected(string flags) =>
        Assert.IsType<Error>(Tar.TryParse(Invocation("tar", flags.Split(' '))));

    [Theory]
    [InlineData("missing")]
    [InlineData("member")]
    [InlineData("close-input")]
    [InlineData("close-replay")]
    [InlineData("close-output")]
    [InlineData("write")]
    [InlineData("admission")]
    [InlineData("rename")]
    [InlineData("cancel")]
    [InlineData("changed")]
    [InlineData("checksum")]
    [InlineData("truncated")]
    [InlineData("trailer")]
    [InlineData("compressed")]
    public async Task RewriteFailurePreservesArchiveAndReleasesStaging(string fault)
    {
        using var cancel = new CancellationTokenSource();
        var budget = new MemoryGovernor(fault == "admission" ? 8192 : TestMemoryBudget.DefaultBytes);
        var host = new MockFileSystem { MemoryBudget = budget, FailOpenFileAppends = fault == "write" };
        var bytes = await TimedArchiveAsync();
        if (fault == "checksum")
            bytes[0] ^= 1;
        if (fault == "truncated")
            bytes = bytes[..^700];
        if (fault == "trailer")
            bytes = [..bytes, ..bytes];
        if (fault == "compressed")
            bytes = [0x1f, 0x8b, ..bytes];
        host.AddFile("/t", bytes);
        host.AddFile("/b", "extra");
        var closes = 0;
        host.AfterDescriptorClose = _ =>
        {
            closes++;
            if (fault == "changed" && closes == 1)
                host.AddFile("/t", "other");
            if (fault == "cancel" && closes == 1)
                cancel.Cancel();
            return (fault, closes) is ("close-input", 1) or ("close-replay", 2) or ("close-output", 3)
                ? new OperationError("close rejected\n") : null;
        };
        if (fault == "rename")
            host.RenameEntryError = (_, _, _) => new FileTransferError(
                new OperationError("rename rejected\n"), FileTransferOperand.Destination);
        var command = Assert.IsType<Tar>(Tar.TryParse(Invocation("tar", fault switch
        {
            "missing" => ["-rf", "t", "b", "missing"],
            "member" => ["--delete", "-f", "t", "a", "missing"],
            _ => ["--delete", "-f", "t", "a"]
        })));
        if (fault == "cancel")
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => command.ExecuteAsync(host, cancel.Token));
        else
        {
            var result = await command.ExecuteAsync(host, cancel.Token);
            Assert.NotEqual(0, result);
            if (fault is "member" or "missing")
                Assert.Equal(2, result);
            Assert.NotEmpty(host.GetOutput(FileDescriptor.StdErr));
        }
        Assert.Equal(fault == "changed" ? "other"u8.ToArray() : bytes, host.ReadFileBytes("/t"));
        Assert.False(host.FileExists("/t.tar-tmp"));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, budget.ReservedBytes);
    }

    private static string ReadMembers(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        using var reader = new TarReader(stream);
        var members = new List<string>();
        while (reader.GetNextEntry() is { } member)
        {
            using var content = new StreamReader(member.DataStream ?? Stream.Null, leaveOpen: true);
            members.Add(member.Name + "=" + content.ReadToEnd());
        }
        return string.Join(',', members);
    }
}
