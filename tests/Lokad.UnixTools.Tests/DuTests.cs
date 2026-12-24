using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tests;

public sealed class DuTests
{
    [Theory]
    [InlineData("-Bh", "1.6K")]
    [InlineData("--block-size=hu", "1.6K")]
    [InlineData("-B1 -Bs", "1.6k")]
    [InlineData("-Bh -B1", "1600")]
    [InlineData("-Bbad -Bh", null)]
    [InlineData("--block-size= -B1", null)]
    public async Task NamedBlockSizePrefixesAreOrdered(string options, string? size)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", new string('a', 1600));
        var tool = Du.TryParse(BuildInvocation("du", ["--apparent-size", .. options.Split(' '), "a"]));
        Assert.NotNull(tool);
        Assert.Equal(size == null ? 1 : 0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(size == null ? "" : size + "\ta\n", host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("--inodes", "2\td/sub\n4\td\n")]
    [InlineData("--inodes --inodes -B4", "2\td/sub\n4\td\n")]
    [InlineData("-S --inodes -c", "2\td/sub\n2\td\n4\ttotal\n")]
    [InlineData("--inodes -t3", "4\td\n")]
    [InlineData("--inodes -s -k", "4\td\n")]
    public async Task InodeTotalsIncludeEachDirectoryAndIgnoreBlockSize(string flags, string expected)
    {
        var host = new MockFileSystem { IncludeListingMetadata = false };
        host.AddFile("/d/a", "a long file");
        host.AddFile("/d/sub/b", "");
        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", [.. flags.Split(' '), "d"])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.All(host.PathInfoBatches, batch => Assert.Equal(FilePathInfoRequest.Metadata, batch.Request));
    }

    [Theory]
    [InlineData("-b --inodes")]
    [InlineData("--inodes -bb")]
    [InlineData("--apparent-size --inodes")]
    public async Task InodesWarnOnceAboutApparentBytes(string flags)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "data");
        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", [.. flags.Split(' '), "a"])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("1\ta\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("du: warning: options --apparent-size and -b are ineffective with --inodes\n",
            host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("--inodes", true, "2\td\n")]
    [InlineData("--inodes -l", true, "3\td\n")]
    [InlineData("--inodes", false, "3\td\n")]
    public async Task InodeDeduplicationUsesOnlyKnownIdentities(string flags, bool known, string expected)
    {
        var files = new MockFileSystem();
        var host = new TestOperationVisitor([]) { FileHost = files };
        var file = Metadata(9, known ? new FileIdentity(host, 1) : null);
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Directory, Metadata(0, null)));
        host.EnqueueDirectoryResult(DirectoryListingResult.Success(
            [new("a", FilePathKind.File), new("b", FilePathKind.File)], [file, file]));
        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", [.. flags.Split(' '), "d"])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, files.GetOutput(FileDescriptor.StdOut));
        Assert.Single(host.PathInfoRequests);
    }

    [Theory]
    [InlineData("--time", "2023-11-14 22:13")]
    [InlineData("--time --time-style=iso", "2023-11-14")]
    [InlineData("--time-style=full-iso --time", "2023-11-14 22:13:20.000000000 +0000")]
    [InlineData("--time=atime --time --time-style=bad --time-style=+%s", "1700000000")]
    [InlineData("--time --time=status --time-style=+%s", "-")]
    [InlineData("--time=use", "-")]
    public async Task Du_ReportsLastTimeFieldAndStyleOrMissingMetadata(string flags, string expected)
    {
        var memory = new MemoryGovernor(TestMemoryBudget.DefaultBytes);
        var host = new MockFileSystem { MemoryBudget = memory };
        host.AddFile("/a", "abc", DateTimeOffset.FromUnixTimeSeconds(1700000000));
        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", ["-b", .. flags.Split(' '), "a"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal($"3\t{expected}\ta\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, memory.ReservedBytes);
    }

    [Theory]
    [InlineData(false, "-bsc", "6\t200")]
    [InlineData(true, "-bsc", "6\t200")]
    [InlineData(false, "-bscS", "3\t100")]
    [InlineData(true, "-bscS", "3\t100")]
    public async Task Du_TimeFollowsTheEntriesIncludedInEachTotal(bool metadata, string flags, string summary)
    {
        var host = new MockFileSystem { IncludeListingMetadata = metadata };
        host.AddDirectory("/r", DateTimeOffset.UnixEpoch.AddSeconds(1));
        host.AddDirectory("/r/s", DateTimeOffset.UnixEpoch.AddSeconds(50));
        host.AddFile("/r/a", "abc", DateTimeOffset.UnixEpoch.AddSeconds(100));
        host.AddFile("/r/s/b", "def", DateTimeOffset.UnixEpoch.AddSeconds(200));
        host.AddFile("/r/skip", "x", DateTimeOffset.UnixEpoch.AddSeconds(300));
        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", flags, "--exclude=skip",
            "--time", "--time-style=+%s", "r")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal($"{summary}\tr\n6\t200\ttotal\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("--time=bad", "--time")]
    [InlineData("--time", "--time-style=bad")]
    public async Task Du_InvalidTimeSelectionFailsBeforeLookup(string first, string last)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsType<Error>(Du.TryParse(BuildInvocation("du", first, last, "absent")));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("invalid time", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("--files0-from=list", 0, "2\t-\n3\tb\n5\ttotal\n")]
    [InlineData("--files0-from=-", 1, "3\tb\n3\ttotal\n")]
    public async Task Du_ListsDistinguishLiteralDashFromBorrowedInput(string option, int status, string expected)
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = 1 };
        host.AddFile("/-", "ab");
        host.AddFile("/b", "abc");
        host.AddFile("/list", "-\0b");
        host.SetStandardInput("-\0b");
        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-bc", "--files0-from=missing", option)));

        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(status == 1, host.GetOutput(FileDescriptor.StdErr).Contains("no file name of '-' allowed"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("a\0\0b\0", 1, "1\ta\0", "2\tb\0", "3\ttotal\0")]
    [InlineData("", 0, "", "", "0\ttotal\0")]
    public async Task Du_EmptyRecordCountsAsAnErrorButEmptyListDoesNotVisitWorkingDirectory(
        string names, int status, string first, string last, string total)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "1");
        host.AddFile("/b", "22");
        host.AddFile("/list", names);
        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-bc0", "--files0-from=list")));
        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(first + last + total, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(status == 1 ? "du: list:2: invalid zero-length file name\n" : "", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-Xone", "--exclude-from=two")]
    [InlineData("--exclude-from=two", "-Xone")]
    public async Task Du_ExclusionsAccumulateBeforeResolvingListedNames(string first, string last)
    {
        var memory = new MemoryGovernor(TestMemoryBudget.DefaultBytes);
        var host = new MockFileSystem { MemoryBudget = memory };
        host.AddFile("/one", "a*\n");
        host.AddFile("/two", "b");
        host.AddFile("/list", "absent\0b\0c\0d\0");
        host.AddFile("/d", "four");
        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-bc", "--files0-from=list",
            first, "--exclude=c", last)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("4\td\n4\ttotal\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, memory.ReservedBytes);
    }

    [Theory]
    [InlineData("--files0-from=missing")]
    [InlineData("-Xmissing")]
    public async Task Du_FailedListStopsBeforeSummary(string option)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-bc", option)));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Contains("missing", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public void Du_CannotCombineListAndPositionalNames() =>
        Assert.IsType<Error>(Du.TryParse(BuildInvocation("du", "--files0-from=list", "a")));

    [Theory]
    [InlineData("-b -B2 -B4", "1\tfile\n")]
    [InlineData("-b -B4 --block-size=2", "2\tfile\n")]
    [InlineData("-b -B0x2", "2\tfile\n")]
    [InlineData("-b -B010", "1\tfile\n")]
    [InlineData("-b -BK", "1K\tfile\n")]
    [InlineData("-b -BKB", "1kB\tfile\n")]
    [InlineData("-b -B1KiB", "1\tfile\n")]
    [InlineData("-b -BKiB", "1KiB\tfile\n")]
    [InlineData("-b -m", "1\tfile\n")]
    [InlineData("-m -b", "3\tfile\n")]
    [InlineData("-b -B4 -t3", "1\tfile\n")]
    [InlineData("-b -t-3", "3\tfile\n")]
    [InlineData("-b -t-2", "")]
    [InlineData("-b -t10 --threshold=1", "3\tfile\n")]
    [InlineData("-b -t1 -t10", "")]
    [InlineData("-b -t1K -c", "3\ttotal\n")]
    public async Task Du_ThresholdUsesBytesBeforeRoundingAndDoesNotFilterTotals(string flags, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/file", "abc");
        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", [.. flags.Split(' '), "file"])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-B0")]
    [InlineData("-B08")]
    [InlineData("-B2b")]
    [InlineData("--block-size=invalid")]
    [InlineData("-t-0")]
    [InlineData("--threshold=bad")]
    public async Task Du_InvalidValuesFailBeforeReplacementOrLookup(string invalid)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsType<Error>(Du.TryParse(BuildInvocation("du", invalid, "-B1", "-t1", "file")));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.NotEmpty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Empty(host.ResolutionBatches);
    }

    [Fact]
    public async Task Du_AllListsFilesAndDirectories()
    {
        var fileSystem = BuildDocsTree();

        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-a", "/docs")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("3\t/docs/a.txt\n5\t/docs/b.txt\n8\t/docs\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Du_UsesKibibyteBlocks()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/payload.bin", new string('a', 1_500));

        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-k", "/payload.bin")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("2\t/payload.bin\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Du_ReportsBytesForFiles()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/alpha.txt", "abcd");
        fileSystem.AddFile("/beta.txt", "xy");

        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-b", "/alpha.txt", "/beta.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("4\t/alpha.txt\n2\t/beta.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Du_LongBytesAliasReportsBytesForFiles()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/alpha.txt", "abcd");

        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "--bytes", "/alpha.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("4\t/alpha.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Du_SummaryOnly()
    {
        var fileSystem = BuildNestedDocsTree();

        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-s", "/docs")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("10\t/docs\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Du_SummarizesDirectoryWithTotal()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/docs");
        fileSystem.AddFile("/docs/a.txt", "abc");
        fileSystem.AddFile("/docs/b.txt", "hello");

        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-s", "-c", "/docs")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("8\t/docs\n8\ttotal\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Du_LongTotalAliasAddsGrandTotal()
    {
        var fileSystem = BuildDocsTree();

        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "--total", "/docs")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("8\t/docs\n8\ttotal\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Du_ShortMaxDepthLimitsDepth()
    {
        var fileSystem = BuildNestedDocsTree();

        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-d", "1", "/docs")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("2\t/docs/archive\n10\t/docs\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Du_LimitsDepthWithMaxDepth()
    {
        var fileSystem = BuildNestedDocsTree();

        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "--max-depth", "1", "/docs")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("2\t/docs/archive\n10\t/docs\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("fr-FR")]
    [InlineData("en-US")]
    public async Task Du_UsesSiUnits(string culture)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/payload.bin", new string('a', 1_500));

        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
            var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "--si", "/payload.bin")));
            Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
            Assert.Equal("1.5k\t/payload.bin\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData("-bk", 1999, "2")]
    [InlineData("-k --bytes", 1999, "1999")]
    [InlineData("-b --apparent-size", 1999, "1999")]
    [InlineData("--apparent-size", 1999, "2")]
    [InlineData("-h --si", 1001, "1.1k")]
    [InlineData("--si -bh", 1024, "1.0K")]
    [InlineData("-h --human-readable", 1999, "2.0K")]
    [InlineData("--si", 10001, "11k")]
    [InlineData("--si", 999999, "1.0M")]
    [InlineData("-h", 1048575, "1.0M")]
    public async Task LastUnitControlsPresentation(string options, int size, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", new string('x', size));
        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", [..options.Split(' '), "a"])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected + "\ta\n", host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-d-2", "1\td\n")]
    [InlineData("-d-1 -d1", "1\td/s\n1\td\n")]
    [InlineData("-d1 --max-depth=-1", "1\td\n")]
    [InlineData("--max-depth=-1 -d-1", "1\td\n")]
    public async Task LastSignedDepthFiltersDisplayWithoutExcludingDescendantBytes(string options, string output)
    {
        var host = new MockFileSystem();
        host.AddFile("/d/s/z", "z");
        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", ["-b", ..options.Split(' '), "d"])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-as")]
    [InlineData("--summarize --all")]
    [InlineData("-sd1")]
    [InlineData("--max-depth=2 -s")]
    [InlineData("-sd-1")]
    [InlineData("-d- -d1")]
    [InlineData("-d1 --max-depth=bad")]
    public async Task InvalidDepthOrSummaryFailsBeforeLookups(string options)
    {
        var host = BuildDocsTree();
        var tool = Assert.IsType<Error>(Du.TryParse(BuildInvocation("du", [..options.Split(' '), "/docs"])));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.PathInfoBatches);
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.NotEmpty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task ZeroDepthSummaryWarnsButStillWritesOneTotal()
    {
        var host = BuildDocsTree();
        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-ssccd0", "--null", "-0", "/docs")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("8\t/docs\08\ttotal\0", host.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("warning", host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task MissingOperandDoesNotDiscardSuccessfulSubtotal()
    {
        var host = BuildDocsTree();
        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-bcc", "/docs", "/missing")));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("8\t/docs\n8\ttotal\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("/missing", host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Du_StaysOnOneFilesystemOptionAsNoOp()
    {
        var fileSystem = BuildDocsTree();

        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-x", "/docs")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("8\t/docs\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-P", FileLinkFollowing.NoFollow, false)]
    [InlineData("--dereference -P", FileLinkFollowing.NoFollow, false)]
    [InlineData("-LH", FileLinkFollowing.Follow, false)]
    [InlineData("-HL", FileLinkFollowing.Follow, true)]
    [InlineData("--dereference-args", FileLinkFollowing.Follow, false)]
    public async Task LastLinkModeControlsRootAndChildLookups(string flags, FileLinkFollowing roots, bool followChildren)
    {
        var files = new MockFileSystem();
        var host = new TestOperationVisitor([]) { FileHost = files };
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Directory, Metadata(0, null)));
        host.EnqueueDirectoryResult(DirectoryListingResult.Success(
            [new("link", FilePathKind.SymbolicLink)], [Metadata(3, null)]));
        if (followChildren)
            host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, Metadata(23, null)));
        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", [..flags.Split(' '), "/dir"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(roots, host.PathInfoRequests[0].LinkFollowing);
        Assert.Equal(followChildren ? 2 : 1, host.PathInfoRequests.Count);
        if (followChildren)
            Assert.Equal(FileLinkFollowing.Follow, host.PathInfoRequests[1].LinkFollowing);
        Assert.Equal(followChildren ? "23\t/dir\n" : "3\t/dir\n", files.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RepeatedOperandsOnlyDeduplicateKnownIdentities(bool known)
    {
        var files = new MockFileSystem();
        var host = new TestOperationVisitor([]) { FileHost = files };
        for (var index = 0; index < 2; index++)
            host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, Metadata(3, known ? new FileIdentity(host, 1) : null)));

        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-bc", "a", "a")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(known ? "3\ta\n3\ttotal\n" : "3\ta\n3\ta\n6\ttotal\n", files.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task KnownDirectoryCycleAndDuplicateFallbackIdentityDoNotCountAgain()
    {
        var files = new MockFileSystem();
        var host = new TestOperationVisitor([]) { FileHost = files };
        var root = Metadata(0, new FileIdentity(host, 1));
        var regular = Metadata(5, new FileIdentity(host, 2));
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Directory, root));
        host.EnqueueDirectoryResult(DirectoryListingResult.Success(
            [new("a", FilePathKind.File), new("b", FilePathKind.File), new("up", FilePathKind.SymbolicLink)],
            [regular, null, null]));
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, regular));
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Directory, root));
        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-Lab", "dir")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Single(host.DirectoryListingRequests);
        Assert.Equal("5\tdir/a\n5\tdir\n", files.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(FileLinkFollowing.Follow, host.PathInfoRequests[^1].LinkFollowing);
    }

    [Theory]
    [InlineData("-l")]
    [InlineData("-ll")]
    [InlineData("--count-links")]
    public async Task CountsAliasesAndRepeatedOperandsWithoutIdentityStorage(string option)
    {
        var memory = new MemoryGovernor(ShellOutputBuffer.TargetBufferSize);
        var files = new MockFileSystem();
        var host = new TestOperationVisitor([]) { FileHost = files, MemoryBudget = memory };
        var file = new FilePathInfo(FilePathKind.File, Metadata(3, new FileIdentity(host, 1)));
        host.EnqueuePathInfo(file);
        host.EnqueuePathInfo(file);
        host.EnqueuePathInfo(file);
        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-bc", option, "a", "b", "a")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("3\ta\n3\tb\n3\ta\n9\ttotal\n", files.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, memory.ReservedBytes);
    }

    [Fact]
    public async Task SeparateDirectoriesCountsLinkedFilesAndStopsAncestorCyclesWithCountLinks()
    {
        var files = new MockFileSystem();
        var host = new TestOperationVisitor([]) { FileHost = files };
        var root = new FilePathInfo(FilePathKind.Directory, Metadata(0, new FileIdentity(host, 1)));
        var sub = new FilePathInfo(FilePathKind.Directory, Metadata(0, new FileIdentity(host, 2)));
        var file = new FilePathInfo(FilePathKind.File, Metadata(5, new FileIdentity(host, 3)));
        host.EnqueuePathInfo(root);
        host.EnqueueDirectoryEntries([new("sub", FilePathKind.SymbolicLink), new("link", FilePathKind.SymbolicLink)]);
        host.EnqueuePathInfo(sub);
        host.EnqueueDirectoryResult(DirectoryListingResult.Success(
            [new("file", FilePathKind.File), new("up", FilePathKind.SymbolicLink)], [file.Metadata, null]));
        host.EnqueuePathInfo(root);
        host.EnqueuePathInfo(file);
        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-blLSc", "dir")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("5\tdir/sub\n5\tdir\n10\ttotal\n", files.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(2, host.DirectoryListingRequests.Count);
    }

    [Fact]
    public async Task PrunesBeforeResolvingExcludedOperandsSubtreesAndBatchedSizes()
    {
        var memory = new MemoryGovernor(TestMemoryBudget.DefaultBytes);
        var host = new MockFileSystem { IncludeListingMetadata = false, MemoryBudget = memory };
        host.AddFile("/dir/a", "a");
        host.AddFile("/dir/skip", "skipped");
        host.AddFile("/dir/z", "last");
        host.AddFile("/dir/sub/inside", "skipped");
        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-bc", "--exclude=skip",
            "--exclude", "sub", "--exclude=missing", "missing", "/dir")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("5\t/dir\n5\ttotal\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(new[] { "/dir", "/dir/a", "/dir/z" },
            host.PathInfoBatches.SelectMany(batch => batch.Paths).Select(path => path.Path));
        Assert.Single(host.DirectoryListingBatches);
        Assert.Equal(0, memory.ReservedBytes);
    }

    [Theory]
    [InlineData("*.x", 6)]
    [InlineData("sub/a", 5)]
    [InlineData("dir/*/a", 5)]
    [InlineData("dir*a", 1)]
    [InlineData("sub/", 7)]
    [InlineData("a", 1)]
    [InlineData("[[:alpha:]]", 1)]
    [InlineData("dir/sub", 5)]
    [InlineData("no", 7)]
    public async Task ExclusionsMatchComponentSuffixesIncludingDots(string pattern, int expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/dir/.x", "1");
        host.AddFile("/dir/sub/a", "22");
        host.AddFile("/dir/a", "3333");
        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-bs", "--exclude", pattern, "./dir")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal($"{expected}\t./dir\n", host.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task DuplicateNeedsNoCreditBeyondTheFirstIdentity()
    {
        var memory = new MemoryGovernor(ShellOutputBuffer.TargetBufferSize + 160);
        var host = new MockFileSystem { SupplyFileIdentities = true, MemoryBudget = memory };
        host.AddFile("/a", "abc");
        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-bc", "a", "a")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("3\ta\n3\ttotal\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, memory.ReservedBytes);
    }

    [Fact]
    public async Task NamedListBatchesExactSizesInOrderWithoutResolvingExcludedNames()
    {
        var memory = new MemoryGovernor(TestMemoryBudget.DefaultBytes);
        var host = new MockFileSystem { MemoryBudget = memory, SupplyFileIdentities = true };
        host.AddFile("/a", "123");
        host.AddFile("/b", "12345");
        host.AddFile("/list", "a\0missing\0skip\0a\0\0b\0a");
        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-bc", "--exclude=skip", "--files0-from=list")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("3\ta\n5\tb\n8\ttotal\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("du: missing: No such file or directory\ndu: list:5: invalid zero-length file name\n",
            host.GetOutput(FileDescriptor.StdErr));
        var first = Assert.Single(host.PathInfoBatches, batch => batch.Paths.Count > 1);
        Assert.Equal(FilePathInfoRequest.MetadataWithExactSize, first.Request);
        Assert.Equal(["/a", "/missing", "/a"], first.Paths.Select(path => path.Path));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, memory.ReservedBytes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ClosedOutputStopsBeforeAnotherMetadataBatchOrListDiagnostic(bool standardInput)
    {
        var memory = new MemoryGovernor(TestMemoryBudget.DefaultBytes);
        var host = new MockFileSystem { MemoryBudget = memory, AppendRemainsOpen = false };
        var names = string.Concat(Enumerable.Repeat("a\0", 128)) + "\0";
        host.AddFile("/a", "1");
        host.AddFile("/list", names);
        host.SetStandardInput(names);
        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-bc",
            standardInput ? "--files0-from=-" : "--files0-from=list")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("1\ta\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        var lookup = Assert.Single(host.PathInfoBatches, batch => batch.Paths[0].Path == "/a");
        Assert.Equal(standardInput ? 1 : 64, lookup.Paths.Count);
        if (standardInput)
            Assert.Equal(2, host.ReadBytesConsumed);
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, memory.ReservedBytes);
    }

    [Fact]
    public async Task NamedListStillRunsWhenOnlyIndividualLookupsFit()
    {
        var memory = new MemoryGovernor(3 * 64 * 1024);
        var host = new MockFileSystem { MemoryBudget = memory };
        host.AddFile("/list", "a\0b\0");
        host.AddFile("/a", "1");
        host.AddFile("/b", "22");
        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-bl", "--files0-from=list")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("1\ta\n2\tb\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.All(host.PathInfoBatches, batch => Assert.Single(batch.Paths));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, memory.ReservedBytes);
    }

    [Fact]
    public async Task CancelDuringRootLookupClosesTheListAndReleasesItsBatch()
    {
        using var cancel = new CancellationTokenSource();
        var memory = new MemoryGovernor(TestMemoryBudget.DefaultBytes);
        var host = new MockFileSystem { MemoryBudget = memory };
        host.AddFile("/list", "a\0b\0");
        host.BeforeGetPathInfo = path => { if (path.Path == "/b") cancel.Cancel(); };
        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-bc", "--files0-from=list")));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, cancel.Token));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, memory.ReservedBytes);
    }

    [Fact]
    public async Task FileListRejectsInvalidUtf8WithoutResolvingAReplacementName()
    {
        var host = new MockFileSystem();
        host.AddFile("/\uFFFD", "bad");
        host.AddFile("/ok", "abc");
        host.SetStandardInputBytes([0xff, 0, .. "ok\0"u8]);
        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-bc", "--files0-from=-")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("du: -:1: invalid UTF-8 in file name\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("3\tok\n3\ttotal\n", host.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task FileListPreservesExplicitReplacementCharactersBetweenInvalidRecords()
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = 2 };
        host.AddFile("/a\uFFFD", "abc");
        host.AddFile("/ok", "xy");
        host.AddFile("/list", [(byte)'a', 0xff, 0, .. "a\uFFFD\0ok\0"u8, 0xc3]);
        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-bc", "--files0-from=list")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("du: list:1: invalid UTF-8 in file name\ndu: list:4: invalid UTF-8 in file name\n",
            host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("3\ta\uFFFD\n2\tok\n5\ttotal\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task FileIdentityAccountingFailsCleanlyWhenOnlyOutputFits()
    {
        var files = new MockFileSystem();
        var memory = new MemoryGovernor(ShellOutputBuffer.TargetBufferSize);
        var host = new TestOperationVisitor([]) { FileHost = files, MemoryBudget = memory };
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, Metadata(2, new FileIdentity(host, 1))));
        var tool = Assert.IsType<Du>(Du.TryParse(BuildInvocation("du", "-bc", "a")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(files.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("memory budget exhausted", files.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, memory.ReservedBytes);
    }

    private static FileMetadata Metadata(long size, FileIdentity? identity) =>
        new(size, DateTimeOffset.UnixEpoch, FileAccessRights.Read, null, null, null, null, identity);

    private static MockFileSystem BuildDocsTree()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/docs");
        fileSystem.AddFile("/docs/a.txt", "abc");
        fileSystem.AddFile("/docs/b.txt", "hello");
        return fileSystem;
    }

    private static MockFileSystem BuildNestedDocsTree()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/docs");
        fileSystem.AddDirectory("/docs/archive");
        fileSystem.AddFile("/docs/readme.txt", "1234");
        fileSystem.AddFile("/docs/archive/old.txt", "12");
        fileSystem.AddFile("/docs/log.txt", "abcd");
        return fileSystem;
    }
}
