using System.IO.Compression;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class ZipCreationFilterTests
{
    [Theory]
    [InlineData("-rDq t.zip d -i *.txt", "d/a.txt d/b.txt d/z/a.txt")]
    [InlineData("-rq --no-dir-entries t.zip d", "d/a.txt d/b.txt d/other d/z/a.txt d/z/c")]
    [InlineData("-q t.zip d d/a.txt", "d/ d/a.txt")]
    [InlineData("-rq t.zip d -i *.txt -x */z/*", "d/a.txt d/b.txt")]
    [InlineData("-rq t.zip d -i *.txt -i */c", "d/a.txt d/b.txt d/z/a.txt d/z/c")]
    [InlineData("-rq t.zip d -i *.txt */c -x */z/* */a.txt", "d/b.txt")]
    [InlineData("-rq t.zip d -i *.txt -x */z/* -x */a.txt", "d/b.txt")]
    [InlineData("-rq t.zip d -x */z/* --include *.txt", "d/a.txt d/b.txt")]
    [InlineData("-rq t.zip d -i=*.txt", "d/a.txt d/b.txt d/z/a.txt")]
    [InlineData("-rq t.zip d -i*.txt --exclude=*/z/*", "d/a.txt d/b.txt")]
    [InlineData("-rq -i *.txt @ t.zip d", "d/a.txt d/b.txt d/z/a.txt")]
    [InlineData("-rq t.zip d -i */c q @ q", "d/z/c q")]
    [InlineData("-rq t.zip d -x d/z/", "d/ d/a.txt d/b.txt d/other d/z/a.txt d/z/c")]
    [InlineData("-rq t.zip d -i@list", "d/a.txt d/b.txt d/z/a.txt d/z/c")]
    [InlineData("-rq t.zip d -x @list", "d/ d/other d/z/")]
    [InlineData("-rq t.zip d -i missing", "")]
    [InlineData("-rq t.zip d -i *.txt -x *", "")]
    public async Task FiltersSelectWholeNamesAcrossDirectoryBoundaries(string arguments, string names)
    {
        var host = Inputs();
        host.AddFile("/list", "*.txt\n*/c");
        Assert.Equal(0, await RunAsync(host, arguments));
        using var archive = new ZipArchive(new MemoryStream(host.ReadFileBytes("/t.zip")));
        Assert.Equal(names.Split(' ', StringSplitOptions.RemoveEmptyEntries),
            archive.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-q t.zip q missing d/a.txt", false)]
    [InlineData("-q - q missing d/a.txt", true)]
    [InlineData("-qMM t.zip q d/a.txt", false)]
    [InlineData("-MM -MM -q - q d/a.txt", true)]
    public async Task SelectionRetainsEachReadableInputOnce(string arguments, bool stdout)
    {
        var host = Inputs();
        Assert.Equal(0, await RunAsync(host, arguments));
        Assert.Equal(!stdout, host.FileExists("/t.zip"));
        var data = stdout ? host.GetOutputBytes(FileDescriptor.StdOut) : host.ReadFileBytes("/t.zip");
        using var archive = new ZipArchive(new MemoryStream(data));
        Assert.Equal(["q", "d/a.txt"], archive.Entries.Select(e => e.FullName));
        var contents = new List<string>();
        foreach (var member in archive.Entries)
        {
            using var reader = new StreamReader(await member.OpenAsync(CancellationToken.None));
            contents.Add(await reader.ReadToEndAsync());
        }
        Assert.Equal(["Q", "A"], contents);
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-q t.zip missing", 12)]
    [InlineData("-q - missing", 12)]
    [InlineData("-qD t.zip d", 12)]
    [InlineData("-qMM t.zip q missing d/a.txt", 18)]
    [InlineData("-q --must-match - q missing d/a.txt", 18)]
    [InlineData("-qrMM t.zip d d/missing", 18)]
    [InlineData("-jq - d/a.txt d/z/a.txt", 16)]
    [InlineData("-q t.zip q q/child", 1)]
    public async Task DiscoveryFailuresDoNotOpenPayloadsOrOutput(string arguments, int status)
    {
        var host = Inputs();
        host.BeforeWritableOpen = _ => throw new InvalidOperationException("unexpected output");
        Assert.Equal(status, await RunAsync(host, arguments));
        Assert.Equal(0, host.ReadCallCount);
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.NotEmpty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task LateSourceErrorCanLeaveAnEarlierEntryOnStdout()
    {
        var host = Inputs();
        host.AddReadOpenError("/bad", "source unavailable\n");
        Assert.Equal(1, await RunAsync(host, "-q - q bad"));
        Assert.Contains("source unavailable", host.GetOutput(FileDescriptor.StdErr));
        Assert.True(host.GetOutputBytes(FileDescriptor.StdOut).AsSpan().StartsWith("PK"u8));
    }

    [Theory]
    [InlineData("-qjr t.zip dir -x dir/x.txt", "x.txt z")]
    [InlineData("-qjr t.zip dir -x x.txt", "x.txt z")]
    [InlineData("-qjr t.zip dir -i dir/x.txt", "")]
    [InlineData("-qjr t.zip dir -x *.txt", "z")]
    [InlineData("-qjr t.zip dir -x *.txt -x dir/z", "z")]
    [InlineData("-qjr t.zip dir -x@p", "x.txt z")]
    [InlineData("-qjr t.zip dir -i *.txt -x */z/*", "")]
    [InlineData("-qjr t.zip dir -i unrelated/*.txt", "x.txt")]
    [InlineData("-qj t.zip x.txt -i dir/x.txt", "x.txt")]
    [InlineData("-qr t.zip dir -x dir/x.txt", "dir/ dir/z")]
    public async Task JunkPathsStripsDirectoriesFromPatternsBeforeMatchingSourceNames(string flags, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/dir/x.txt", "nested");
        host.AddFile("/x.txt", "root");
        host.AddFile("/dir/z", "z");
        host.AddFile("/p", "dir/x.txt\n");
        Assert.Equal(0, await RunAsync(host, flags));
        using var archive = new ZipArchive(new MemoryStream(host.ReadFileBytes("/t.zip")));
        Assert.Equal(expected.Split(' ', StringSplitOptions.RemoveEmptyEntries),
            archive.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
        if (archive.GetEntry("x.txt") is { } member)
        {
            using var reader = new StreamReader(await member.OpenAsync(CancellationToken.None));
            Assert.Equal(flags.Contains(" t.zip x.txt ") ? "root" : "nested", await reader.ReadToEndAsync());
        }
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task JunkedExclusionCanExposeACollisionBeforeAnyPayloadOrOutputIsOpened()
    {
        var host = Inputs();
        host.BeforeWritableOpen = _ => throw new InvalidOperationException("unexpected output");
        Assert.Equal(16, await RunAsync(host, "-rjq t.zip d -x d/z/a.txt"));
        Assert.Equal(0, host.ReadCallCount);
        Assert.False(host.FileExists("/t.zip"));
        Assert.Contains("conflicting archive member", host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task RejectedFilesAreNeverOpenedAndDoNotCollideAfterFlattening()
    {
        var host = Inputs();
        host.AddReadOpenError("/d/z/a.txt", "must not open\n");
        var opened = new List<string>();
        host.AfterReadOpen = file =>
        {
            opened.Add(file.Path);
            return Task.CompletedTask;
        };
        Assert.Equal(0, await RunAsync(host, "-rjq t.zip d -i *.txt -x *z*"));
        using var archive = new ZipArchive(new MemoryStream(host.ReadFileBytes("/t.zip")));
        Assert.Equal(["a.txt", "b.txt"], archive.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
        Assert.Equal(["/d/a.txt", "/d/b.txt"], opened.Order(StringComparer.Ordinal));
        Assert.Equal(2, host.DirectoryListingBatches.Sum(batch => batch.Count));
    }

    [Theory]
    [InlineData("-rq t.zip d -i", 16)]
    [InlineData("-rq t.zip d -x", 16)]
    [InlineData("-rq t.zip d -i @missing", 18)]
    [InlineData("-rq t.zip d -x d/*", 12)]
    [InlineData("-rq - d -x *", 12)]
    public async Task InvalidOrFullyExcludedInputLeavesNoOutput(string arguments, int status)
    {
        var host = Inputs();
        Assert.Equal(status, await RunAsync(host, arguments));
        Assert.False(host.FileExists("/t.zip"));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.NotEmpty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task FilteredUpdateOnlyReplacesSelectedMembers()
    {
        var host = Inputs();
        Assert.Equal(0, await RunAsync(host, "-q t.zip d/a.txt q"));
        host.AddFile("/d/a.txt", "replacement");
        host.AddFile("/q", "unselected");
        Assert.Equal(0, await RunAsync(host, "-rq t.zip d q -i *.txt -x */z/*"));
        using var archive = new ZipArchive(new MemoryStream(host.ReadFileBytes("/t.zip")));
        var contents = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var member in archive.Entries)
        {
            using var reader = new StreamReader(await member.OpenAsync(CancellationToken.None));
            contents.Add(member.FullName, await reader.ReadToEndAsync());
        }
        Assert.Equal(3, contents.Count);
        Assert.Equal("replacement", contents["d/a.txt"]);
        Assert.Equal("Q", contents["q"]);
        Assert.Equal("B", contents["d/b.txt"]);
        Assert.False(host.FileExists("/t.zip.zip-tmp"));
    }

    [Theory]
    [InlineData("-i missing")]
    [InlineData("-x *")]
    public async Task EmptyUpdatePreservesArchiveBytes(string filter)
    {
        var host = Inputs();
        Assert.Equal(0, await RunAsync(host, "-q t.zip q"));
        var original = host.ReadFileBytes("/t.zip");
        Assert.Equal(12, await RunAsync(host, $"-rq t.zip d {filter}"));
        Assert.Equal(original, host.ReadFileBytes("/t.zip"));
    }

    [Fact]
    public async Task DiscoveryMustAdmitRetainedInputsBeforeOpeningDestination()
    {
        var host = Inputs();
        host.MemoryBudget = new MemoryGovernor(1024);
        Assert.NotEqual(0, await RunAsync(host, "-rq t.zip d -i *.txt"));
        Assert.Contains("memory budget", host.GetOutput(FileDescriptor.StdErr));
        Assert.False(host.FileExists("/t.zip"));
    }

    private static MockFileSystem Inputs()
    {
        var host = new MockFileSystem();
        host.AddFile("/d/a.txt", "A");
        host.AddFile("/d/b.txt", "B");
        host.AddFile("/d/z/c", "C");
        host.AddFile("/d/z/a.txt", "Z");
        host.AddFile("/d/other", "X");
        host.AddFile("/q", "Q");
        return host;
    }

    private static async Task<int> RunAsync(MockFileSystem host, string arguments)
    {
        var tool = Zip.TryParse(BuildInvocation("zip", arguments.Split(' ')));
        Assert.NotNull(tool);
        var result = await tool.ExecuteAsync(host, CancellationToken.None);
        Assert.Equal(0, host.OpenFileCount);
        return result;
    }
}
