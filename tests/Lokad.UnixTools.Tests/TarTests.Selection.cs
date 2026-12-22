using System.Formats.Tar;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed partial class TarTests
{
    [Theory]
    [InlineData("--sort=name")]
    [InlineData("--sort=none --sort=name")]
    public async Task SortByNameOrdersEachDirectoryAndKeepsContentsPaired(string options)
    {
        var host = new MockFileSystem();
        host.AddFile("/d/😀", "four");
        host.AddFile("/d/\uE000", "three");
        host.AddFile("/d/b/z", "two");
        host.AddFile("/d/b/a", "one");
        host.AddFile("/a", "last");
        var create = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar",
            ["-cf", "t", "d", "a", .. options.Split(' ')])));
        Assert.Equal(0, await create.ExecuteAsync(host, CancellationToken.None));
        var read = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", "-xOf", "t")));
        Assert.Equal(0, await read.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("onetwothreefourlast", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public void SortValidatesOverriddenModes() =>
        Assert.IsType<Error>(Tar.TryParse(BuildInvocation("tar", "-cf", "t", "--sort=bad", "--sort=name", "d")));

    [Theory]
    [InlineData("--occurrence a", "A", 0)]
    [InlineData("--occurrence=2 a", "B", 0)]
    [InlineData("--occurrence=2 --occurrence=1 a", "A", 0)]
    [InlineData("--occurrence=2 --occurrence=0 a", "AB", 0)]
    [InlineData("--occurrence=2 a d/f", "BY", 0)]
    [InlineData("--occurrence=2 d", "YZ", 0)]
    [InlineData("--occurrence=2 --wildcards d/*", "Y", 0)]
    [InlineData("--occurrence=3 a", "", 2)]
    public async Task OccurrenceCountsEachRequestAndKeepsDirectoryChildren(string flags, string expected, int status)
    {
        using var a = new MemoryStream("A"u8.ToArray());
        using var b = new MemoryStream("B"u8.ToArray());
        using var x = new MemoryStream("X"u8.ToArray());
        using var y = new MemoryStream("Y"u8.ToArray());
        using var z = new MemoryStream("Z"u8.ToArray());
        var host = new MockFileSystem();
        host.AddFile("/t", await CreateArchiveAsync(
            new PaxTarEntry(TarEntryType.RegularFile, "a") { DataStream = a },
            new PaxTarEntry(TarEntryType.Directory, "d/"),
            new PaxTarEntry(TarEntryType.RegularFile, "d/f") { DataStream = x },
            new PaxTarEntry(TarEntryType.RegularFile, "a") { DataStream = b },
            new PaxTarEntry(TarEntryType.Directory, "d/"),
            new PaxTarEntry(TarEntryType.RegularFile, "d/f") { DataStream = y },
            new PaxTarEntry(TarEntryType.RegularFile, "d/g") { DataStream = z }));
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", ["-xOf", "t", .. flags.Split(' ')])));
        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        if (status == 0)
            Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        else
            Assert.Contains("Required occurrence", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-cf t --occurrence=1 a")]
    [InlineData("-tf t --occurrence")]
    [InlineData("-tf t --occurrence=-1 a")]
    [InlineData("-tf t --occurrence=x --occurrence=1 a")]
    public async Task InvalidOccurrencesFailBeforeArchiveAccess(string args)
    {
        var host = new MockFileSystem();
        host.AddFile("/t", "preserved");
        var tool = Tar.TryParse(BuildInvocation("tar", args.Split(' ')));
        Assert.NotNull(tool);
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.NotEmpty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal("preserved", host.ReadFile("/t"));
        Assert.Equal(0, host.ReadCallCount);
    }

    [Theory]
    [InlineData("-tf t -X p -X q", "d/\n", 0)]
    [InlineData("tfX t p --exclude-from=q", "d/\n", 0)]
    [InlineData("-tf t -Xp -Xp", "d/\nd/b\n", 0)]
    [InlineData("-tf t --ignore-case -X upper --no-ignore-case --exclude=A", "a\nd/\n", 0)]
    [InlineData("-tf t --no-wildcards --exclude=d/*", "a\nd/\nd/b\n", 0)]
    [InlineData("-tf t --wildcards *b", "d/b\n", 0)]
    [InlineData("-tf t --wildcards --ignore-case -T glob", "d/b\n", 0)]
    [InlineData("-tf t --wildcards --no-wildcards *b", "", 2)]
    [InlineData("-tf t --ignore-case D --no-ignore-case a", "a\nd/\nd/b\n", 0)]
    [InlineData("-tf t D --ignore-case", "", 2)]
    [InlineData("-tf t -X missing", "", 2)]
    [InlineData("-xOf t --wildcards [ad]/*", "B", 0)]
    public async Task MatchFlagsApplyToSubsequentRequestsAndPatternFiles(string args, string expected, int status)
    {
        var host = new MockFileSystem();
        host.AddFile("/t", await SelectionArchiveAsync());
        host.AddFile("/p", "a\n");
        host.AddFile("/q", "d/b");
        host.AddFile("/upper", "B\n");
        host.AddFile("/glob", "*B\n");
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", args.Split(' '))));
        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(status == 0, host.GetOutputBytes(FileDescriptor.StdErr).Length == 0);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task CreationValidatesEveryExclusionFileBeforeOpeningTheArchive()
    {
        var host = new MockFileSystem();
        host.AddFile("/t", "sentinel");
        host.AddFile("/p", "exclude\n");
        host.AddFile("/a", "source");
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", "-cf", "t", "-X", "p", "-X", "missing", "a")));
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("sentinel", host.ReadFile("/t"));
        Assert.Contains("missing", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("--exclude=d", "a\n")]
    [InlineData("--exclude=d/", "a\nd/\nd/b\n")]
    [InlineData("--exclude=d/*", "a\nd/\n")]
    [InlineData("--exclude=a --exclude=[b]", "d/\n")]
    [InlineData("d/b --exclude=d", "")]
    [InlineData("--no-recursion d", "d/\n")]
    [InlineData("d --no-recursion", "d/\nd/b\n")]
    [InlineData("--no-recursion --recursion d", "d/\nd/b\n")]
    [InlineData("--no-recursion", "a\nd/\nd/b\n")]
    public async Task Selection_AppliesGlobExclusionsAndPositionalDirectoryRecursion(string args, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/t", await SelectionArchiveAsync());
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", ["-tf", "t", .. args.Split(' ')])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("--exclude=ignored --exclude=*.log d", "d/\nd/a\n", 0)]
    [InlineData("--no-recursion d --recursion d/ignored", "d/\nd/ignored/\nd/ignored/b\n", 0)]
    [InlineData("d/a --exclude=a d/a", "d/a\n", 0)]
    [InlineData("--exclude=missing missing d/a", "d/a\n", 0)]
    [InlineData("--exclude=d d/a", "", 0)]
    [InlineData("d/a --exclude=a", "d/a\n", 2)]
    public async Task Creation_PrunesBeforeListingAndPreservesEarlierSelections(string args, string expected, int status)
    {
        var host = new MockFileSystem();
        host.AddFile("/d/ignored/b", "B");
        host.AddFile("/d/file.log", "log");
        host.AddFile("/d/a", "A");
        host.BeforeListDirectory = path =>
        {
            if (args.Contains("--exclude=ignored"))
                Assert.NotEqual("/d/ignored", path.Path);
            if (args.Contains("--no-recursion"))
                Assert.NotEqual("/d", path.Path);
        };
        var create = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", ["-cf", "t", .. args.Split(' ')])));
        Assert.Equal(status, await create.ExecuteAsync(host, CancellationToken.None));
        var list = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", "tf", "t")));
        Assert.Equal(0, await list.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-ttf t")]
    [InlineData("-t --list --file=t")]
    [InlineData("-tvf t")]
    [InlineData("tfv t")]
    [InlineData("tttf t")]
    [InlineData("-xvvf t")]
    public async Task RepeatedListAndVerbose_ShowStoredMetadataOnce(string arguments)
    {
        using var content = new MemoryStream("A"u8.ToArray());
        var host = new MockFileSystem();
        host.AddFile("/t", await CreateArchiveAsync(new UstarTarEntry(TarEntryType.RegularFile, "a")
        {
            DataStream = content, ModificationTime = DateTimeOffset.FromUnixTimeSeconds(60),
            UserName = "foo", GroupName = "bar", Mode = (UnixFileMode)0x9ec
        }));
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", arguments.Split(' '))));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("-rwsr-xr-- foo/bar           1 1970-01-01 00:01 a\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(arguments.Contains('x'), host.FileExists("/a"));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("cfv", "-")]
    [InlineData("-cvf", "t")]
    [InlineData("-cvvf", "t")]
    public async Task VerboseCreate_KeepsReportsOutOfTheArchive(string option, string archive)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "data", DateTimeOffset.UnixEpoch);
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", option, archive, "a")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        var report = host.GetOutput(archive == "-" ? FileDescriptor.StdErr : FileDescriptor.StdOut);
        if (option.Contains("vv"))
            Assert.EndsWith(" 4 1970-01-01 00:00 a\n", report);
        else
            Assert.Equal("a\n", report);
        var bytes = archive == "-" ? host.GetOutputBytes(FileDescriptor.StdOut) : host.ReadFileBytes("/t");
        using var stream = new MemoryStream(bytes);
        using var reader = new TarReader(stream);
        Assert.Equal("a", reader.GetNextEntry()?.Name);
        Assert.Null(reader.GetNextEntry());
    }

    [Theory]
    [InlineData("cfzT", "-archive", "-list")]
    [InlineData("cTzf", "-list", "-archive")]
    public async Task TraditionalKey_ConsumesValuesInOptionOrder(string key, string first, string second)
    {
        var host = new MockFileSystem();
        host.AddFile("/-list", "source\n");
        host.AddFile("/source", "payload");
        var create = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", key, first, second)));
        Assert.Equal(0, await create.ExecuteAsync(host, CancellationToken.None));
        Assert.True(host.ReadFileBytes("/-archive").AsSpan().StartsWith(new byte[] { 0x1f, 0x8b }));

        var list = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", "tf", "-archive")));
        Assert.Equal(0, await list.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("source\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("cf")]
    [InlineData("tfT", "t")]
    [InlineData("cff", "t", "t", "a")]
    [InlineData("ctf", "t")]
    [InlineData("t-f", "t")]
    public void TraditionalKey_RejectsMalformedRequests(params string[] args) =>
        Assert.IsType<Error>(Tar.TryParse(BuildInvocation("tar", args)));

    [Theory]
    [InlineData("-tf", "a", "missing", "a\n")]
    [InlineData("-xf", "a", "missing", "")]
    [InlineData("-tf", "a", "a", "a\n")]
    [InlineData("-tf", "d", "d/b", "d/\nd/b\n")]
    [InlineData("-xf", "d/", "d/b", "")]
    [InlineData("-tf", "d/b", "d", "d/\nd/b\n")]
    public async Task MemberSelection_CreditsTheFirstRequestAndPreservesEarlierEffects(
        string option, string first, string second, string stdout)
    {
        var host = new MockFileSystem();
        host.AddFile("/t", await SelectionArchiveAsync());
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", option, "t", first, second)));
        var missing = second != "d";
        Assert.Equal(missing ? 2 : 0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(stdout, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(missing ? $"tar: {second}: Not found in archive\ntar: Exiting with failure status due to previous errors\n" : "",
            host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(option == "-xf" && first == "a", host.FileExists("/a"));
        Assert.Equal(option == "-xf" && first == "d/", host.FileExists("/d/b"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-tf")]
    [InlineData("-xf")]
    public async Task MemberSelection_DiagnosesAllAbsentNamesInOrder(string option)
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes(await SelectionArchiveAsync());
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", option, "-", "x", "/a", "./a")));
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("tar: x: Not found in archive\ntar: /a: Not found in archive\ntar: ./a: Not found in archive\n" +
            "tar: Exiting with failure status due to previous errors\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.False(host.FileExists("/a"));
    }

    [Theory]
    [InlineData("-tf", true)]
    [InlineData("-tf", false)]
    [InlineData("-xf", true)]
    [InlineData("-xf", false)]
    public async Task ArchiveInput_DistinguishesZeroBytesFromAnEmptyArchive(string option, bool stdin)
    {
        foreach (var size in new[] { 0, 1024 })
        {
            var host = new MockFileSystem();
            if (stdin)
                host.SetStandardInputBytes(new byte[size]);
            else
                host.AddFile("/t", new byte[size]);
            var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", option, stdin ? "-" : "t")));
            Assert.Equal(size == 0 ? 2 : 0, await tool.ExecuteAsync(host, CancellationToken.None));
            Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
            Assert.Equal(size == 0 ? "tar: This does not look like a tar archive\n" : "", host.GetOutput(FileDescriptor.StdErr));
            Assert.Equal(0, host.OpenFileCount);
        }
    }

    [Theory]
    [InlineData("-tf", false)]
    [InlineData("-tf", true)]
    [InlineData("-xf", true)]
    public async Task ArchiveInput_ReplaysFragmentedMagicOnNonSeekableFile(string option, bool compressed)
    {
        var bytes = await SelectionArchiveAsync();
        if (compressed)
            bytes = CompressArchive(bytes);
        var files = new MockFileSystem();
        files.AddFile("/t", "unused");
        var host = new TestOperationVisitor([]) { FileHost = files };
        host.EnqueueByteReadResult(bytes.AsMemory(0, 1), ByteReadResult.Success(1, false));
        host.EnqueueByteReadResult(bytes.AsMemory(1), ByteReadResult.Success(bytes.Length - 1, true));

        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", option, "t")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(files.GetOutput(FileDescriptor.StdErr));
        if (option == "-xf")
            Assert.Equal("B", files.ReadFile("/d/b"));
        else
            Assert.Equal("a\nd/\nd/b\n", files.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(option == "-xf" ? 3 : 1, host.ClosedDescriptors.Count);
        Assert.Equal(0, files.OpenFileCount);
    }

    [Theory]
    [InlineData("-tf", true, false, 2)]
    [InlineData("-tzf", true, false, 0)]
    [InlineData("-tf", false, false, 0)]
    [InlineData("-tf", false, true, 1)]
    [InlineData("-tzf", true, true, 1)]
    public async Task ArchiveInput_RecognizesGzipAndChecksTheTrailer(string option, bool stdin, bool truncate, int status)
    {
        var bytes = CompressArchive(await SelectionArchiveAsync());
        if (truncate)
            bytes = bytes[..^1];
        var host = new MockFileSystem();
        if (stdin)
            host.SetStandardInputBytes(bytes);
        else
            host.AddFile("/unnamed", bytes);
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", option, stdin ? "-" : "unnamed")));
        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        if (status == 0)
            Assert.Equal("a\nd/\nd/b\n", host.GetOutput(FileDescriptor.StdOut));
        else if (status == 2)
            Assert.Contains("-z", host.GetOutput(FileDescriptor.StdErr));
        else
            Assert.StartsWith("tar: ", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    private static async Task<byte[]> SelectionArchiveAsync()
    {
        using var a = new MemoryStream("A"u8.ToArray());
        using var b = new MemoryStream("B"u8.ToArray());
        return await CreateArchiveAsync(
            new PaxTarEntry(TarEntryType.RegularFile, "a") { DataStream = a },
            new PaxTarEntry(TarEntryType.Directory, "d/"),
            new PaxTarEntry(TarEntryType.RegularFile, "d/b") { DataStream = b });
    }
}
