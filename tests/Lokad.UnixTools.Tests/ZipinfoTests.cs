using System.IO.Compression;
using Lokad.UnixTools.Tests.EndToEnd;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed class ZipinfoTests
{
    [Theory]
    [InlineData("zipinfo", "-1")]
    [InlineData("/usr/bin/zipinfo", "-1")]
    [InlineData("unzip", "-Z -1")]
    [InlineData("unzip", "-Z1")]
    [InlineData("unzip", "-Z1htz")]
    [InlineData("zipinfo", "-1htz")]
    [InlineData("zipinfo", "-2")]
    public async Task NamesOnly_PreservesNamesAndDirectorySuffixesWithoutExtracting(string command, string options)
    {
        var host = new MockFileSystem();
        host.AddFile("/archive.zip", CreateArchive());
        var tool = Parse(command, [..options.Split(' '), "/archive.zip"]);

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("docs/\ndocs/a.txt\ndocs/sub/\ndocs/sub/b.TXT\ncafé space.csv\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.False(host.FileExists("/docs/a.txt"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("zipinfo", "-1")]
    [InlineData("unzip", "-Z1")]
    public async Task NamesOnly_ReadsStandardInput(string command, string option)
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes(CreateArchive());
        Assert.Equal(0, await Parse(command, option, "-", "docs/a.txt").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("docs/a.txt\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("docs/*", "docs/\ndocs/a.txt\ndocs/sub/\ndocs/sub/b.TXT\n")]
    [InlineData("docs/sub/", "docs/sub/\n")]
    [InlineData("*.txt", "docs/a.txt\n")]
    [InlineData("docs/?.txt", "docs/a.txt\n")]
    [InlineData("docs/[a-c].txt", "docs/a.txt\n")]
    [InlineData("café*.csv", "café space.csv\n")]
    [InlineData("*/", "docs/\ndocs/sub/\n")]
    [InlineData("docs/*/", "docs/sub/\n")]
    public async Task NamesOnly_SelectsMembersWithLiteralAndWildcardFilters(string pattern, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/archive.zip", CreateArchive());
        Assert.Equal(0, await Parse("zipinfo", "-1", "/archive.zip", pattern).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("zipinfo", "-1C")]
    [InlineData("unzip", "-Z1C")]
    public async Task Filters_SupportCaseInsensitiveMatchingAndMultipleExclusions(string command, string options)
    {
        var host = new MockFileSystem();
        host.AddFile("/archive.zip", CreateArchive());
        Assert.Equal(0, await Parse(command, options, "/archive.zip", "DOCS/*", "*.CSV", "-x", "*/SUB*", "*.CSV")
            .ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("docs/\ndocs/a.txt\n", host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("zipinfo", "-1")]
    [InlineData("unzip", "-Z1")]
    public async Task DirectoryWildcardExclusions_KeepFileEntries(string command, string options)
    {
        var host = new MockFileSystem();
        host.AddFile("/archive.zip", CreateArchive());

        Assert.Equal(0, await Parse(command, options, "/archive.zip", "-x", "*/")
            .ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("docs/a.txt\ndocs/sub/b.TXT\ncafé space.csv\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("", "       6 b- stor 02-Jan-24 03:04 docs/a.txt")]
    [InlineData("-s", "       6 b- stor 02-Jan-24 03:04 docs/a.txt")]
    [InlineData("-m", "       6 b- 0% stor 02-Jan-24 03:04 docs/a.txt")]
    [InlineData("-l", "       6 b-        6 stor 02-Jan-24 03:04 docs/a.txt")]
    [InlineData("-lT", "stor 240102.030406 docs/a.txt")]
    public async Task Listings_ReportStoredMetadataAndSummaries(string options, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/archive.zip", CreateArchive());
        Assert.Equal(0, await Parse("zipinfo", [..options.Split(' ', StringSplitOptions.RemoveEmptyEntries), "/archive.zip"])
            .ExecuteAsync(host, CancellationToken.None));
        var output = host.GetOutput(FileDescriptor.StdOut);
        Assert.StartsWith("Archive:  /archive.zip\nZip file size: ", output);
        Assert.Contains("number of entries: 5\n", output);
        Assert.Contains("-rw-r--r--", output);
        Assert.Contains(expected, output);
        Assert.Contains("5 files, 12 bytes uncompressed, 12 bytes compressed:  0.0%\n", output);
        Assert.DoesNotContain("archive comment", output);
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-h", true, false)]
    [InlineData("-t", false, true)]
    [InlineData("-ht", true, true)]
    public async Task Summaries_CanBeRequestedWithoutMemberRows(string options, bool header, bool totals)
    {
        var host = new MockFileSystem();
        host.AddFile("/archive.zip", CreateArchive());
        Assert.Equal(0, await Parse("zipinfo", options, "/archive.zip").ExecuteAsync(host, CancellationToken.None));
        var output = host.GetOutput(FileDescriptor.StdOut);
        Assert.Equal(header, output.Contains("Archive:"));
        Assert.Equal(totals, output.Contains("5 files, 12 bytes uncompressed"));
        Assert.DoesNotContain("docs/a.txt", output);
    }

    [Theory]
    [InlineData("-2htz", true, true, true)]
    [InlineData("-s-h-t", false, false, false)]
    [InlineData("--h-t", false, false, false)]
    [InlineData("-z", true, true, true)]
    [InlineData("-sl1", false, false, false)]
    public async Task ListingOptions_ControlSummariesAndComments(string options, bool header, bool totals, bool comment)
    {
        var host = new MockFileSystem();
        host.AddFile("/archive.zip", CreateArchive());
        Assert.Equal(0, await Parse("zipinfo", options, "/archive.zip").ExecuteAsync(host, CancellationToken.None));
        var output = host.GetOutput(FileDescriptor.StdOut);
        Assert.Contains("docs/a.txt", output);
        Assert.Equal(header, output.Contains("Archive:"));
        Assert.Equal(totals, output.Contains("5 files,"));
        Assert.Equal(comment, output.Contains("archive comment"));
    }

    [Fact]
    public async Task SelectedMemberTotals_OnlyCountIncludedEntries()
    {
        var host = new MockFileSystem();
        host.AddFile("/archive.zip", CreateArchive());
        Assert.Equal(0, await Parse("zipinfo", "-2t", "/archive.zip", "docs/*", "-x", "docs/sub/*")
            .ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("docs/\ndocs/a.txt\n2 files, 6 bytes uncompressed, 6 bytes compressed:  0.0%\n", host.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Verbose_ReportsCrcCommentsAndCompressionWithoutOpeningMembers()
    {
        var bytes = CreateArchive();
        // An unsupported compression method proves inspection does not decompress members.
        var central = bytes.AsSpan().IndexOf("PK\x01\x02"u8);
        central += 4 + bytes.AsSpan(central + 4).IndexOf("PK\x01\x02"u8);
        bytes[central + 10] = 93;
        var host = new MockFileSystem();
        host.AddFile("/archive.zip", bytes);
        Assert.Equal(0, await Parse("zipinfo", "-vT", "/archive.zip").ExecuteAsync(host, CancellationToken.None));
        var output = host.GetOutput(FileDescriptor.StdOut);
        Assert.Contains("Central directory entry #1:", output);
        Assert.Contains("zstd", output);
        Assert.Contains("32-bit CRC value (hex):                          9f606eec", output);
        Assert.Contains("240102.030406", output);
        Assert.Contains("archive comment", output);
        Assert.Contains("entry comment", output);
    }

    [Theory]
    [InlineData("-m")]
    [InlineData("-l")]
    public async Task CompressedListings_ReportTheStoredCompressionMethodAndSizes(string option)
    {
        using var bytes = new MemoryStream();
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var content = archive.CreateEntry("repeat.txt", CompressionLevel.Optimal).Open();
            content.Write(Enumerable.Repeat((byte)'a', 2000).ToArray());
        }
        using var inspection = new ZipArchive(new MemoryStream(bytes.ToArray()), ZipArchiveMode.Read);
        var compressedSize = inspection.Entries[0].CompressedLength;
        var host = new MockFileSystem();
        host.AddFile("/archive.zip", bytes.ToArray());

        Assert.Equal(0, await Parse("zipinfo", option, "/archive.zip").ExecuteAsync(host, CancellationToken.None));
        var output = host.GetOutput(FileDescriptor.StdOut);
        Assert.Contains("defN", output);
        Assert.Contains(option == "-m" ? "99%" : compressedSize.ToString().PadLeft(9), output);
        Assert.Contains($"1 file, 2000 bytes uncompressed, {compressedSize} bytes compressed:", output);
    }

    [Theory]
    [InlineData("zipinfo", "-1")]
    [InlineData("unzip", "-Z1")]
    public async Task MalformedArchives_ReportInvokedCommand(string command, string option)
    {
        var host = new MockFileSystem();
        host.AddFile("/broken.zip", new byte[] { 1, 2, 3 });
        Assert.Equal(1, await Parse(command, option, "/broken.zip").ExecuteAsync(host, CancellationToken.None));
        Assert.StartsWith(command + ": ", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("zipinfo", "--help")]
    [InlineData("unzip", "-Z --help")]
    public async Task Help_DescribesCommonOptions(string command, string options)
    {
        var host = new MockFileSystem();
        Assert.Equal(0, await Parse(command, options.Split(' ')).ExecuteAsync(host, CancellationToken.None));
        var output = host.GetOutput(FileDescriptor.StdOut);
        Assert.Contains("zipinfo", output);
        Assert.Contains("-v", output);
        Assert.Contains("-x", output);
        Assert.Contains("-C", output);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-1")]
    [InlineData("-p /archive.zip")]
    [InlineData("/archive.zip -x")]
    [InlineData("-x skip /archive.zip")]
    public async Task InvalidArguments_FailBeforeReading(string arguments)
    {
        var host = new MockFileSystem();
        Assert.Equal(2, await Parse("zipinfo", arguments.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .ExecuteAsync(host, CancellationToken.None));
        Assert.StartsWith("zipinfo: ", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.ReadCallCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OutputClosureAndFailure_StopListingAndCloseInput(bool fail)
    {
        var host = new MockFileSystem();
        host.AddFile("/archive.zip", CreateArchive());
        host.BeforeAppend = (descriptor, _, _) =>
        {
            host.AppendError = descriptor == FileDescriptor.StdOut && fail ? new OperationError("output failed\n") : null;
            host.AppendRemainsOpen = descriptor != FileDescriptor.StdOut;
        };
        Assert.Equal(fail ? 1 : 0, await Parse("zipinfo", "-1", "/archive.zip").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(1, host.AppendCallCount);
        Assert.Equal(fail ? "zipinfo: output failed\n" : "", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("zipinfo -1")]
    [InlineData("unzip -Z -1")]
    [InlineData("unzip -Z1")]
    [InlineData("zipinfo -M1")]
    public async Task RegisteredCommands_RunThroughTheShell(string command)
    {
        var tree = EndToEndHarness.BuildTree([("/a.txt", "alpha\n")]);
        await using var result = await EndToEndHarness.RunScriptAsync($"zip /bundle.zip /a.txt && {command} /bundle.zip", tree);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("a.txt\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("zipinfo", "-1", "absent")]
    [InlineData("zipinfo", "-1", "*.missing")]
    [InlineData("unzip", "-Z1", "absent")]
    public async Task UnmatchedFilters_ReportFailureAndCloseInput(string command, string options, string pattern)
    {
        var host = new MockFileSystem();
        host.AddFile("/archive.zip", CreateArchive());

        Assert.Equal(11, await Parse(command, options, "/archive.zip", pattern).ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal($"{command}: filename not matched: {pattern}\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task PartiallyMatchedFilters_WarnWithoutFailingOrDuplicatingMembers()
    {
        var host = new MockFileSystem();
        host.AddFile("/archive.zip", CreateArchive());

        Assert.Equal(0, await Parse("zipinfo", "-1", "/archive.zip", "docs/a.txt", "docs/a.*", "absent")
            .ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("docs/a.txt\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("zipinfo: filename not matched: docs/a.*\nzipinfo: filename not matched: absent\n", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(true, "keep.txt\n")]
    [InlineData(false, "--help\n")]
    public async Task LiteralMemberBoundaries_PreserveOptionLookingNames(bool exclusions, string expected)
    {
        using var bytes = new MemoryStream();
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in new[] { "-h-t", "--help", "--", "keep.txt" })
                archive.CreateEntry(name);
        }
        var host = new MockFileSystem();
        host.AddFile("/archive.zip", bytes.ToArray());
        string[] arguments = exclusions ? ["-1", "/archive.zip", "-x", "-h-t", "--help", "--"]
            : ["-1", "--", "/archive.zip", "--help"];

        Assert.Equal(0, await Parse("zipinfo", arguments).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PatternMatching_EnforcesWorkLimitForIncludesAndExclusions(bool exclusion)
    {
        using var bytes = new MemoryStream();
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
            archive.CreateEntry(new string('a', 60_000));
        var host = new MockFileSystem();
        host.AddFile("/archive.zip", bytes.ToArray());
        var pattern = "*" + new string('a', 20_000) + "b";
        string[] arguments = exclusion ? ["-1", "/archive.zip", "-x", pattern] : ["-1", "/archive.zip", pattern];

        Assert.Equal(1, await Parse("zipinfo", arguments).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("zipinfo: member pattern matching exceeds its work limit\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LiteralMatching_ConsumesSharedWorkLimitAcrossEntries(bool exclusion)
    {
        var name = new string('a', 60_000);
        using var bytes = new MemoryStream();
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            for (var index = 0; index < 20; index++)
                archive.CreateEntry(name);
        }
        var host = new MockFileSystem();
        host.AddFile("/archive.zip", bytes.ToArray());
        string[] arguments = exclusion ? ["-1", "/archive.zip", "-x", name] : ["-1", "/archive.zip", name];

        Assert.Equal(1, await Parse("zipinfo", arguments).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("zipinfo: member pattern matching exceeds its work limit\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task CanceledInspection_ClosesOwnedInput()
    {
        using var cancel = new CancellationTokenSource();
        var host = new MockFileSystem();
        host.AddFile("/archive.zip", CreateArchive());
        // Cancel after the header is written, before member selection begins.
        host.BeforeAppend = (_, _, _) => cancel.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Parse("zipinfo", "-s", "/archive.zip").ExecuteAsync(host, cancel.Token));
        Assert.Equal(0, host.OpenFileCount);
    }

    private static IShellTool Parse(string command, params string[] arguments) =>
        Assert.IsAssignableFrom<IShellTool>(Unzip.TryParse(ZipTestHelpers.Invocation(command, arguments))
            ?? Zipinfo.TryParse(ZipTestHelpers.Invocation(command, arguments)));

    private static byte[] CreateArchive()
    {
        using var bytes = new MemoryStream();
        using (var archive = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            archive.Comment = "archive comment";
            foreach (var name in new[] { "docs/", "docs/a.txt", "docs/sub/", "docs/sub/b.TXT", "café space.csv" })
            {
                var entry = archive.CreateEntry(name, CompressionLevel.NoCompression);
                entry.LastWriteTime = new DateTimeOffset(2024, 1, 2, 3, 4, 6, TimeSpan.Zero);
                entry.ExternalAttributes = unchecked((int)((name.EndsWith('/') ? 0x41edu : 0x81a4u) << 16));
                if (name == "docs/a.txt") entry.Comment = "entry comment";
                if (name.EndsWith('/')) continue;
                using var content = entry.Open();
                content.Write(name == "docs/a.txt" ? "alpha\n"u8 : "xyz"u8);
            }
        }
        return bytes.ToArray();
    }
}
