using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed partial class LsTests
{
    [Theory]
    [InlineData("-u", "b\na\nc\n")]
    [InlineData("-tc", "c\nb\na\n")]
    [InlineData("-tu --time=modification", "a\nc\nb\n")]
    [InlineData("--time=mtime", "a\nc\nb\n")]
    [InlineData("-t --time=access --time=mtime", "a\nc\nb\n")]
    [InlineData("-t --time=mtime --time=access", "b\na\nc\n")]
    [InlineData("--time=use --time=mtime --time=use", "b\na\nc\n")]
    [InlineData("--time=ctime -u -c", "c\nb\na\n")]
    [InlineData("-cu --sort=name", "a\nb\nc\n")]
    [InlineData("--sort=name -u", "a\nb\nc\n")]
    [InlineData("-ru", "c\na\nb\n")]
    [InlineData("-Su", "a\nb\nc\n")]
    public async Task SelectedTimeAndSortModeAreIndependent(string flags, string expected) =>
        Assert.Equal(expected, await ListWithTimesAsync(flags));

    [Theory]
    [InlineData("-lu", "0 a|3 b|- c")]
    [InlineData("-lut", "3 b|0 a|- c")]
    [InlineData("-lc", "1 a|2 b|3 c")]
    [InlineData("--time=status -lt", "3 c|2 b|1 a")]
    [InlineData("-lu --time=mtime", "3 a|1 b|2 c")]
    public async Task LongListingsDisplayTheSelectedTimeAndDistinguishUnknownFromEpoch(string flags, string expected)
    {
        var lines = await ListWithTimesAsync(flags + " --time-style=+%s");
        Assert.Equal(expected.Split('|'), lines.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => string.Join(' ', line.Split(' ').TakeLast(2))));
    }

    private static async Task<string> ListWithTimesAsync(string flags)
    {
        var files = new MockFileSystem();
        var host = new TestOperationVisitor([]) { FileHost = files };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        host.EnqueueDirectoryResult(DirectoryListingResult.Success(
            [new DirectoryEntry("a", FilePathKind.File), new DirectoryEntry("b", FilePathKind.File),
             new DirectoryEntry("c", FilePathKind.File)],
            [Metadata(3, 0, 1), Metadata(1, 3, 2), Metadata(2, null, 3)]));
        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", [.. flags.Split(' '), "d"])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(files.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Single(host.PathInfoRequests);
        return files.GetOutput(FileDescriptor.StdOut);

        static FileMetadata Metadata(int modified, int? access, int changed) =>
            new(1, DateTimeOffset.FromUnixTimeSeconds(modified), FileAccessRights.Read,
                DateTimeOffset.FromUnixTimeSeconds(changed), access is { } time ? DateTimeOffset.FromUnixTimeSeconds(time) : null,
                null, null, null);
    }

    [Theory]
    [InlineData("x~\n", "--hide=a", "--hide", "b")]
    [InlineData(".x~\na\nb\nx~\n", "--hide=a", "-A", "--hide=b")]
    [InlineData(".x~\nb\nx~\n", "-A", "--hide=b", "-I", "a")]
    [InlineData("a\nb\n", "-ABB")]
    [InlineData("a\nb\n", "--ignore-backups", "-A")]
    [InlineData(".x~\na\nb\n", "-A", "-I*~")]
    [InlineData("x~\n", "-B", "--hide=x~", "x~")]
    public async Task HideAndIgnoreRulesOnlyApplyToDirectoryEntries(string expected, params string[] options)
    {
        var host = new MockFileSystem();
        foreach (var name in new[] { ".x~", "a", "b", "x~" })
            host.AddFile("/" + name, "");
        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", options)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("\"é \\302\\205\\\"\\\\\"/\n", "-QQ")]
    [InlineData("\"é \\302\\205\\\"\\\\\"/\n", "-q", "--quote-name", "-q")]
    [InlineData("é \u0085\"\\/\n", "-QN")]
    [InlineData("é\\ \\302\\205\"\\\\/\n", "-Qb")]
    [InlineData("é ?\"\\/\n", "-qqN")]
    [InlineData("é \u0085\"\\/\n", "--hide-control-chars", "--show-control-chars")]
    [InlineData("é \u0085\"\\/\0", "-qQ", "--zero")]
    [InlineData("é ?\"\\/\0", "--zero", "-q")]
    [InlineData("\"é \\302\\205\\\"\\\\\"/\0", "--zero", "-Q")]
    public async Task NameStyleLeavesIndicatorAndRecordBoundaryOutsideQuotes(string expected, params string[] options)
    {
        var host = new MockFileSystem();
        host.AddDirectory("/é \u0085\"\\");
        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", ["-p", .. options])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("a\nb\nc\n", FilePathInfoRequest.Metadata, "-St")]
    [InlineData("b\nc\na\n", FilePathInfoRequest.MetadataWithExactSize, "-tS")]
    [InlineData("b\nc\na\n", FilePathInfoRequest.MetadataWithExactSize, "-SS")]
    [InlineData("a\nc\nb\n", FilePathInfoRequest.MetadataWithExactSize, "-trr", "--sort=size")]
    [InlineData("a\nb\nc\n", FilePathInfoRequest.Metadata, "--sort=size", "-tt")]
    [InlineData("c\nb\na\n", FilePathInfoRequest.KindOnly, "-S", "--reverse", "--sort=name")]
    public async Task LastSortSelectsComparisonAndRequiredMetadata(string expected,
        FilePathInfoRequest request, params string[] options)
    {
        var host = new MockFileSystem { IncludeListingMetadata = false };
        host.AddFile("/d/b", "bbbb", DateTimeOffset.UnixEpoch);
        host.AddFile("/d/a", "a", DateTimeOffset.UnixEpoch);
        host.AddFile("/d/c", "cc", DateTimeOffset.UnixEpoch);
        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", [.. options, "d"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        var entries = host.PathInfoBatches.Skip(1);
        if (request == FilePathInfoRequest.KindOnly)
            Assert.Empty(entries);
        else
            Assert.Equal(request, Assert.Single(entries).Request);
    }

    [Theory]
    [InlineData("x10.z\nx2.a\n", "--sort=name")]
    [InlineData("x2.a\nx10.z\n", "-v")]
    [InlineData("x2.a\nx10.z\n", "-X")]
    [InlineData("x10.z\nx2.a\n", "-vr")]
    [InlineData("x10.z\nx2.a\n", "-v", "--sort=extension", "-r")]
    public async Task VersionAndExtensionOrdering(string expected, params string[] options)
    {
        var host = new MockFileSystem();
        host.AddFile("/x2.a", "x");
        host.AddFile("/x10.z", "x");
        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", options)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData(".x\na b\nd\n", "-aA")]
    [InlineData(".\n..\n.x\na b\nd\n", "-A", "--all")]
    [InlineData(".\n..\n.x\n", "-a", "-I*")]
    [InlineData(".\n..\na b\nd\n", "-a", "-I[.]x", "--ignore=.x")]
    [InlineData(".\n..\n.x\na b\nd\n", "-a", "-I[.]x")]
    [InlineData(".x\n", "-A", "-I", "d", "--ignore=a*")]
    [InlineData("a b\nd\n", "--hyperlink=never", "--hyperlink=never")]
    [InlineData("a b\nd\n", "--hyperlink=always", "--hyperlink=never")]
    [InlineData("a b\nd\n", "--hyperlink=auto", "--hyperlink", "--hyperlink=auto")]
    [InlineData("a b\nd\n", "--color", "--color=never", "--color", "-11")]
    [InlineData("a\\ b\0d\0", "--zero", "-b")]
    [InlineData("a b\0d\0", "-bb", "--zero", "--zero")]
    [InlineData("a b*\0d/\0", "-FF", "--zero")]
    [InlineData("a b\nd/\n", "-Fp")]
    [InlineData("a b*\nd/\n", "-pF")]
    [InlineData("a b\nd/\n", "-F", "--file-type")]
    [InlineData("a b\nd\n", "-F", "--indicator-style=none")]
    [InlineData("a b\nd\n", "--classify=auto")]
    [InlineData("d/\na b*\n", "--classify", "--group-directories-first")]
    [InlineData("d/\na b*\n.x*\n", "--classify=always", "--group-directories-first", "-Ar")]
    public async Task FiltersAndDecoratesVisibleEntries(string expected, params string[] options)
    {
        var host = new MockFileSystem();
        host.AddFile("/.x", "hidden");
        host.AddFile("/a b", "a");
        host.AddDirectory("/d");
        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", options)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("--format=bad", "--format=long")]
    [InlineData("--quoting-style=bad", "--quoting-style=literal")]
    [InlineData("--time=bad", "--time=mtime")]
    [InlineData("--time=c", "--time=atime")]
    [InlineData("--sort=bad", "--sort=time")]
    [InlineData("--indicator-style=bad", "--indicator-style=slash")]
    [InlineData("--classify=bad", "--classify")]
    [InlineData("--hyperlink=bad", "--hyperlink=never")]
    [InlineData("--hyperlink=never", "--hyperlink=always")]
    [InlineData("--color=bad", "--color=never")]
    [InlineData("--color=", "--color")]
    public async Task RejectsInvalidChoicesAndUnsupportedFinalModes(string first, string last)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsAssignableFrom<IShellTool>(Ls.TryParse(BuildInvocation("ls", first, last)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.NotEmpty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.PathInfoBatches);
    }

    [Fact]
    public async Task ClassificationOnlyLooksUpUnknownFileAccessAndKeepsUnsortedOrder()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Directory, default));
        host.EnqueueDirectoryEntries([new("z", FilePathKind.File), new("sub", FilePathKind.Directory),
            new("p", FilePathKind.Fifo), new("s", FilePathKind.Socket), new("link", FilePathKind.SymbolicLink),
            new("a", FilePathKind.File)]);
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, default));
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File,
            new FileMetadata(null, default, FileAccessRights.Execute, null, null, null, null, null)));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Ls>(Ls.TryParse(BuildInvocation("ls", "-FUr", "--group-directories-first", "/")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("z\nsub/\np|\ns=\nlink@\na*\n"u8.ToArray(), Assert.Single(host.Appends).Content);
        Assert.Equal(new[] { "/", "/z", "/a" }, host.PathInfoRequests.Select(p => p.Path));
    }
}
