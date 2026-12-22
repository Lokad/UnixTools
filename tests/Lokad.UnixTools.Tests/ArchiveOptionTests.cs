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
    [InlineData("-o t.zip -d", 10)]
    [InlineData("-o -q -d first -d second t.zip", 10)]
    [InlineData("-qdfirst -d first t.zip", 10)]
    [InlineData("--directory=first -dsecond t.zip", 10)]
    public async Task InvalidExtractionDirectoryCannotCreateOrOverwrite(string arguments, int status)
    {
        var host = new MockFileSystem
        {
            CreateDirectoryOverride = _ => throw new InvalidOperationException("Unexpected directory creation"),
            BeforeWritableOpen = _ => throw new InvalidOperationException("Unexpected file creation")
        };
        host.AddFile("/t.zip", MemberZip("a"));
        host.AddFile("/second/a", "OLD");
        var command = Unzip.TryParse(ZipTestHelpers.Invocation("unzip", arguments.Split(' ')));

        Assert.Equal(status, await Assert.IsType<Error>(command).ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("-d", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("OLD", host.ReadFile("/second/a"));
        Assert.Equal(0, host.ReadCallCount);
    }

    [Theory]
    [InlineData("-d first t.zip -d second")]
    [InlineData("t.zip -d first -d second")]
    [InlineData("t.zip -dfirst -dfirst")]
    [InlineData("t.zip -o")]
    [InlineData("-q t.zip -o")]
    [InlineData("-o t.zip -o")]
    [InlineData("-qqo t.zip --")]
    [InlineData("-o -- t.zip --")]
    public async Task AbsentDashMemberCannotAuthorizeExtraction(string arguments)
    {
        var host = new MockFileSystem
        {
            BeforeWritableOpen = _ => throw new InvalidOperationException("Unexpected file creation")
        };
        host.AddFile("/t.zip", MemberZip("a"));
        host.AddFile("/a", "keep");
        host.AddFile("/second/a", "old");
        var command = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", arguments.Split(' '))));
        Assert.Equal(11, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("filename not matched: -", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("keep", host.ReadFile("/a"));
        Assert.Equal("old", host.ReadFile("/second/a"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-d first t.zip -d second")]
    [InlineData("t.zip -d first -d second")]
    [InlineData("-qdfirst t.zip -d second")]
    public async Task SecondDirectoryAfterArchiveSelectsTwoMembersInFirstDirectory(string arguments)
    {
        var host = new MockFileSystem();
        host.AddFile("/t.zip", MemberZip("a", "-d", "second"));
        var command = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", arguments.Split(' '))));
        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("X", host.ReadFile("/first/-d"));
        Assert.Equal("X", host.ReadFile("/first/second"));
        Assert.False(host.FileExists("/first/a"));
        Assert.False(host.FileExists("/second/a"));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("unzip", "-q t.zip -o", "", "/-o")]
    [InlineData("unzip", "-q t.zip -d out -o", "", "/out/-o")]
    [InlineData("unzip", "-p t.zip -o", "X", "")]
    [InlineData("unzip", "-p t.zip -t", "X", "")]
    [InlineData("unzip", "-p t.zip -x a -x -o -t", "X", "")]
    [InlineData("unzip", "-Z1 t.zip -1", "-1\n", "")]
    [InlineData("zipinfo", "-1 t.zip -1", "-1\n", "")]
    [InlineData("zipinfo", "-1 t.zip -o", "-o\n", "")]
    public async Task MemberSelectionCannotEnableOptions(string tool, string arguments, string stdout, string written)
    {
        var host = new MockFileSystem();
        host.AddFile("/t.zip", MemberZip("a", "-o", "-t", "-x", "-1"));
        host.AddFile("/a", "keep");
        var invocation = ZipTestHelpers.Invocation(tool, arguments.Split(' '));
        var command = Assert.IsAssignableFrom<IShellTool>(tool == "unzip" ? Unzip.TryParse(invocation) : Zipinfo.TryParse(invocation));
        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(stdout, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("keep", host.ReadFile("/a"));
        Assert.False(host.FileExists("/-t"));
        Assert.False(host.FileExists("/out/a"));
        if (written.Length != 0)
            Assert.Equal("X", host.ReadFile(written));
        else
            Assert.False(host.FileExists("/-o"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-cf=out -C=d a")]
    [InlineData("cf =out -C=d a")]
    [InlineData("-c -f =out -C =d a")]
    [InlineData("--create --file==out --directory==d a")]
    public async Task TarPreservesEqualsInArchiveAndDirectory(string arguments)
    {
        var host = new MockFileSystem();
        host.AddFile("/out", "keep");
        host.AddFile("/d/a", "wrong");
        host.AddFile("/=d/a", "right");
        var command = Assert.IsType<Tar>(Tar.TryParse(ZipTestHelpers.Invocation("tar", arguments.Split(' '))));
        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("keep", host.ReadFile("/out"));
        await using var reader = new TarReader(new MemoryStream(host.ReadFileBytes("/=out")));
        var entry = await reader.GetNextEntryAsync();
        Assert.NotNull(entry);
        Assert.Equal("a", entry.Name);
        Assert.NotNull(entry.DataStream);
        using var data = new StreamReader(entry.DataStream);
        Assert.Equal("right", await data.ReadToEndAsync());
        Assert.Null(await reader.GetNextEntryAsync());
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-qo -d=d t.zip")]
    [InlineData("-qod=d t.zip")]
    [InlineData("-qo t.zip -d=d")]
    [InlineData("-qo t.zip -d =d")]
    [InlineData("-qo --directory==d t.zip")]
    public async Task UnzipPreservesEqualsInExtractionDirectory(string arguments)
    {
        var host = new MockFileSystem();
        host.AddFile("/t.zip", MemberZip("a"));
        host.AddFile("/d/a", "keep");
        host.AddFile("/=d/a", "replace");
        var command = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", arguments.Split(' '))));
        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("keep", host.ReadFile("/d/a"));
        Assert.Equal("X", host.ReadFile("/=d/a"));
        Assert.Equal(0, host.OpenFileCount);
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
        host.AddFile("/t.zip", MemberZip("-d"));
        var command = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip",
            "-oo", "-d", "-d", "t.zip", "-d")));

        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("X", host.ReadFile("/-d/-d"));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task RepeatedPipeFlagWritesEachMemberOnce()
    {
        var host = new MockFileSystem();
        host.AddFile("/t.zip", MemberZip("a"));
        var command = Assert.IsType<Unzip>(Unzip.TryParse(ZipTestHelpers.Invocation("unzip", "-pp", "t.zip")));

        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("X", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.False(host.FileExists("/a"));
    }

    [Theory]
    [InlineData("unzip", "-qqo t.zip --", "", true)]
    [InlineData("unzip", "-p t.zip --", "X", false)]
    [InlineData("unzip", "-Z1 t.zip --", "--\n", false)]
    [InlineData("zipinfo", "-1 t.zip --", "--\n", false)]
    [InlineData("zipinfo", "-1 t.zip -- -o", "--\n-o\n", false)]
    [InlineData("unzip", "-p -- t.zip [-]x", "X", false)]
    public async Task LiteralDoubleDashSelectsOnlyRequestedMembers(string name, string args, string stdout, bool extract)
    {
        var host = new MockFileSystem();
        host.AddFile("/t.zip", MemberZip("a", "--", "-o", "-x"));
        host.AddFile("/a", "old");
        var factory = UnixToolRegistry.CreateAll(UnixToolOptions.Default).Factories[name];
        Assert.Equal(0, await factory(ZipTestHelpers.Invocation(name, args.Split(' '))).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(stdout, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("old", host.ReadFile("/a"));
        Assert.Equal(extract, host.FileExists("/--"));
        Assert.False(host.FileExists("/-o"));
        Assert.False(host.FileExists("/-x"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-x a -d o b", true)]
    [InlineData("-x a -do -x b", true)]
    [InlineData("-x a b -d o", false)]
    [InlineData("-d o -x a b", false)]
    public async Task DestinationEndsExclusions(string options, bool includesB)
    {
        var host = new MockFileSystem();
        host.AddFile("/t.zip", MemberZip("a", "b", "c"));
        var command = UnixToolRegistry.CreateAll(UnixToolOptions.Default).Factories["unzip"](
            ZipTestHelpers.Invocation("unzip", ["-qqo", "t.zip", ..options.Split(' ')]));
        Assert.Equal(0, await command.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.False(host.FileExists("/o/a"));
        Assert.Equal(includesB, host.FileExists("/o/b"));
        Assert.Equal("X", host.ReadFile("/o/c"));
        Assert.Equal(0, host.OpenFileCount);
    }

    private static byte[] MemberZip(params string[] names)
    {
        using var buffer = new MemoryStream();
        using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in names)
            {
                using var output = archive.CreateEntry(name).Open();
                output.Write("X"u8);
            }
        }
        return buffer.ToArray();
    }
}
