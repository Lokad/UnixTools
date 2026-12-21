using System.Formats.Tar;
using System.IO.Compression;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class ArchiveOptionTests
{
    [Theory]
    [InlineData("-cf first -f result a")]
    [InlineData("-cf first -f first a")]
    [InlineData("-c --file=first -fresult missing")]
    [InlineData("-cffirst --file result a")]
    [InlineData("-tf first -f result")]
    public async Task RepeatedArchiveNameRejectsTheEntireOperation(string arguments)
    {
        var host = new MockFileSystem();
        host.AddFile("/first", "kept");
        host.AddFile("/result", "OLD");
        host.AddFile("/a", "A");
        var command = Tar.TryParse(ZipTestHelpers.Invocation("tar", arguments.Split(' ')));

        Assert.Equal(2, await Assert.IsType<Error>(command).ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("Multiple archive files", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("kept", host.ReadFile("/first"));
        Assert.Equal("OLD", host.ReadFile("/result"));
        Assert.Equal(0, host.ReadCallCount);
    }

    [Theory]
    [InlineData("-o -q -d first -d second t.zip", 10)]
    [InlineData("-qdfirst -d first t.zip", 10)]
    [InlineData("--directory=first -dsecond t.zip", 10)]
    [InlineData("-d first t.zip -d second", 11)]
    [InlineData("t.zip -d first -d second", 11)]
    [InlineData("t.zip -dfirst -dfirst", 11)]
    public async Task RepeatedExtractionDirectoryCannotCreateOrOverwrite(string arguments, int status)
    {
        var host = new MockFileSystem
        {
            CreateDirectoryOverride = _ => throw new InvalidOperationException("Unexpected directory creation"),
            BeforeWritableOpen = _ => throw new InvalidOperationException("Unexpected file creation")
        };
        host.AddFile("/t.zip", SingleMemberZip("a"));
        host.AddFile("/second/a", "OLD");
        var command = Unzip.TryParse(ZipTestHelpers.Invocation("unzip", arguments.Split(' ')));

        Assert.Equal(status, await Assert.IsType<Error>(command).ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("-d", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("OLD", host.ReadFile("/second/a"));
        Assert.Equal(0, host.ReadCallCount);
    }

    [Fact]
    public async Task TarDashPrefixedOptionValuesAndOperandsAreLiteral()
    {
        var host = new MockFileSystem();
        host.AddFile("/-f", "a\n");
        host.AddFile("/a", "A");
        host.AddFile("/--file=literal", "B");
        var command = Assert.IsType<Tar>(Tar.TryParse(ZipTestHelpers.Invocation("tar",
            "-ccfout", "-T", "-f", "--", "--file=literal")));

        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        await using var reader = new TarReader(new MemoryStream(host.ReadFileBytes("/out")));
        var names = new List<string>();
        while (await reader.GetNextEntryAsync() is { } entry)
            names.Add(entry.Name);
        Assert.Equal(["--file=literal", "a"], names.Order());
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task UnzipDashPrefixedDirectoryAndMemberAreLiteral()
    {
        var host = new MockFileSystem();
        host.AddFile("/t.zip", SingleMemberZip("-d"));
        var command = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip",
            "-oo", "-d", "-d", "t.zip", "--", "-d")));

        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("X", host.ReadFile("/-d/-d"));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task RepeatedPipeFlagWritesEachMemberOnce()
    {
        var host = new MockFileSystem();
        host.AddFile("/t.zip", SingleMemberZip("a"));
        var command = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", "-pp", "t.zip")));

        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("X", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.False(host.FileExists("/a"));
    }

    private static byte[] SingleMemberZip(string name)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        using (var output = archive.CreateEntry(name).Open())
            output.Write("X"u8);
        return buffer.ToArray();
    }
}
