using System.Text;
using Lokad.ContentAddr;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tools.Rg;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    [Fact]
    public async Task FixedCountUsesOneHitPerRecordAcrossBatchesIncludingUnterminatedEnd()
    {
        var host = new MockFileSystem();
        host.AddFile("/input", string.Concat(Enumerable.Repeat("xxy\nxyxy\nx\ny\n", 300)) + "xy");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-Fc", "xy", "/input")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("601\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-A")]
    [InlineData("-B")]
    [InlineData("-C")]
    [InlineData("-m")]
    public async Task Rg_RejectsNegativeZeroCountsBeforeReading(string option)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsType<Error>(
            SearchTestTools.ParseRg(BuildInvocation("rg", option, "-0", "alpha", "-")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("-0", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.ReadCallCount);
    }

    [Theory]
    [InlineData("-C")]
    [InlineData("-A")]
    [InlineData("-B")]
    [InlineData("-m")]
    [InlineData("-M")]
    [InlineData("-E")]
    public async Task Rg_InvalidUnicodeValueProducesAConversionError(string option)
    {
        await using var fileSystem = new RgTestHost();
        var tool = Assert.IsType<global::Lokad.UnixTools.Tools.Error>(SearchTestTools.ParseRg(BuildInvocation("rg", option, "-😀", "alpha", "/file.txt")));

        Assert.Equal(2, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("-😀", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_FindsMatch()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/file.txt", "hello\nworld\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "hello", "/file.txt")));
        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));

        Assert.Equal("hello\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_LineNumbers()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/file.txt", "a\nb\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-n", "b", "/file.txt")));
        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));

        Assert.Equal("2:b\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_NoLineNumberDisablesLineNumbers()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/file.txt", "a\nb\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-n", "--no-line-number", "b", "/file.txt")));
        await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal("b\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_NoLineNumber_ShortOption()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/file.txt", "a\nb\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-n", "-N", "b", "/file.txt")));
        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));

        Assert.Equal("b\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_FilePatternSearchesSmallPatternFile()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/patterns.txt", "foo\nbar\n");
        await fileSystem.AddFileAsync("/orders2025.tsv", "foo\nbaz\nbar\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-N", "-f", "/patterns.txt", "/orders2025.tsv")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("foo\nbar\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_FilePatternMissingFileReturnsTwo()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/file.txt", "foo\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-f", "/missing-patterns.txt", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(
            "rg: /missing-patterns.txt: No such file or directory\n",
            fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_FilePatternMalformedRegexReturnsTwo()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/patterns.txt", "(\n");
        await fileSystem.AddFileAsync("/file.txt", "foo\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-f", "/patterns.txt", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.StartsWith("rg: regex parse error: ", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_NoHeadingIsAccepted()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/file.txt", "hello\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--no-heading", "hello", "/file.txt")));
        await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal("hello\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-i", "Hello\nhello\n")]
    [InlineData("-in -i", "1:Hello\n2:hello\n")]
    [InlineData("--ignore-case --ignore-case", "Hello\nhello\n")]
    [InlineData("-isi", "Hello\nhello\n")]
    [InlineData("-i --ignore-case -s", "Hello\n")]
    [InlineData("-iiS", "Hello\n")]
    [InlineData("--ignore-case --smart-case -i", "Hello\nhello\n")]
    [InlineData("-sis", "Hello\n")]
    [InlineData("-SiS", "Hello\n")]
    [InlineData("-S --smart-case -i", "Hello\nhello\n")]
    [InlineData("--case-sensitive -i -s", "Hello\n")]
    public async Task Rg_LastCaseOptionWinsWhenFlagsAreRepeated(string options, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("Hello\nhello\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", [.. options.Split(' '), "Hello", "-"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_InvertMatchOutputsNonMatchingLines()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/file.txt", "hit\nmiss\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-v", "hit", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("miss\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_LongInvertMatchOutputsNonMatchingLines()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/file.txt", "hit\nmiss\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--invert-match", "hit", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("miss\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_QuietSuppressesOutputAndReturnsMatchStatus()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/file.txt", "hello\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-q", "hello", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_LongQuietSuppressesOutputAndReturnsNoMatchStatus()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/file.txt", "hello\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--quiet", "missing", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_OnlyMatchingOutputsEachMatch()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/file.txt", "foo123bar456\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-o", "[0-9]+", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("123\n456\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_LongOnlyMatchingOutputsEachMatch()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/file.txt", "foo foo\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--only-matching", "-F", "foo", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("foo\nfoo\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_FilePatternOnlyMatchingUsesAllPatterns()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/patterns.txt", "foo\n[0-9]+\n");
        await fileSystem.AddFileAsync("/file.txt", "foo123bar\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-o", "-f", "/patterns.txt", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("foo\n123\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_FilePatternFixedStringUsesLiteralPatterns()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/patterns.txt", "a.c\n");
        await fileSystem.AddFileAsync("/file.txt", "abc\na.c\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-F", "-f", "/patterns.txt", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("a.c\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_IncompleteUnicodeEscapeFromShellShape_MatchesLiteralText()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/file.txt", "displayName = \"\\uD83\"\n");

        var tool = SearchTestTools.ParseRg(
            BuildInvocation("rg", @"displayName\s*=.*(\uD83)", "/file.txt")) ?? throw new InvalidOperationException("rg did not parse.");
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("displayName = \"\\uD83\"\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_MalformedDotNetRegex_ReturnsRgDiagnostic()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/file.txt", "sample\n");

        var tool = SearchTestTools.ParseRg(
            BuildInvocation("rg", "(", "/file.txt")) ?? throw new InvalidOperationException("rg did not parse.");
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        var stderr = fileSystem.GetOutput(FileDescriptor.StdErr);
        Assert.StartsWith("rg: regex parse error: ", stderr);
        Assert.DoesNotContain("RegexParseException", stderr);
    }

    [Fact]
    public async Task Rg_ValidDotNetUnicodeEscape_StillMatchesCharacter()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/file.txt", "smile \u263A\n");

        var tool = SearchTestTools.ParseRg(
            BuildInvocation("rg", @"\u263A", "/file.txt")) ?? throw new InvalidOperationException("rg did not parse.");
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("smile \u263A\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_GlobIncludeExcludes()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/a.txt", "hello\n");
        await fileSystem.AddFileAsync("/b.log", "hello\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-g", "*.txt", "hello", "/")));
        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));

        Assert.Equal("/a.txt:hello\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_HiddenFilesRequireFlag()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/.hidden.txt", "hello\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "hello", "/")));
        await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));

        await using var hiddenFileSystem = new RgTestHost();
        await hiddenFileSystem.AddFileAsync("/.hidden.txt", "hello\n");

        var toolWithHidden = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--hidden", "hello", "/")));
        await toolWithHidden.ExecuteAsync(hiddenFileSystem.Host, CancellationToken.None);

        Assert.Equal("/.hidden.txt:hello\n", hiddenFileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_HiddenFiles_ShortOption()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/.hidden.txt", "hello\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-.", "hello", "/")));
        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));

        Assert.Equal("/.hidden.txt:hello\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_FilesWithMatches()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/file.txt", "hello\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--files-with-matches", "hello", "/")));
        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));

        Assert.Equal("/file.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_FilePatternFilesWithMatches()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/patterns.txt", "hello\n");
        await fileSystem.AddFileAsync("/data/file.txt", "hello\n");
        await fileSystem.AddFileAsync("/data/other.txt", "bye\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "--files-with-matches", "-f", "/patterns.txt", "/data")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/data/file.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_FilePatternContextOutput()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/patterns.txt", "hit\n");
        await fileSystem.AddFileAsync("/file.txt", "before\nhit\nafter\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-C", "1", "-f", "/patterns.txt", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("before\nhit\nafter\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_FilesWithMatches_ShortOption()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/file.txt", "hello\n");
        await fileSystem.AddFileAsync("/other.txt", "bye\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-l", "hello", "/")));
        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));

        Assert.Equal("/file.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_ListFiles()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/file.txt", "hello\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--files", "/")));
        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));

        Assert.Equal("/file.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_ListFilesIgnoresMissingPatternFile()
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/file.txt", "hello\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "--files", "-f", "/missing-patterns.txt", "/")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/file.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_SearchReportsErrorWhenItWouldReadTooManyFiles()
    {
        await using var fileSystem = new RgTestHost();
        for (var index = 0; index < SearchTestTools.FileLimit + 1; index++)
        {
            await fileSystem.AddFileAsync($"/file-{index}.txt", "hello\n");
        }

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "hello", "/")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Equal(SearchTestTools.FileLimit, fileSystem.GetOutput(FileDescriptor.StdOut).Count(value => value == '\n'));
        Assert.Equal($"rg: this search would open and read over {SearchTestTools.FileLimit} files\n", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_UsesLiveMemoryInsteadOfAdvertisedFileSize()
    {
        var store = new MemoryStore();
        var blob = store[(await store.WriteAsync("hello\n"u8.ToArray(), CancellationToken.None)).Hash];
        var source = TreeSource.Source(TreeSource.BlobFile("large.txt", 128L * 1024L * 1024L + 1L, blob));
        await using var fileSystem = new RgTestHost(source);

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "hello", "/large.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("hello\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(".gz")]
    [InlineData(".zip")]
    [InlineData(".ref")]
    [InlineData(".xlsx")]
    [InlineData(".png")]
    [InlineData(".jpg")]
    [InlineData(".jpeg")]
    [InlineData(".pptx")]
    [InlineData(".docx")]
    [InlineData(".idx")]
    [InlineData(".pdf")]
    [InlineData(".PNG")]
    [InlineData(".ReF")]
    [InlineData(".é.PDF")]
    public async Task Rg_ExplicitBinaryFileReportsMatchWithoutRawBytes(string extension)
    {
        await using var fileSystem = new RgTestHost();
        var path = "/foo" + extension;
        await fileSystem.AddFileAsync(path, "hello\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "hello", path)));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("binary file matches\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_ListFilesDoesNotApplySearchFileSizeLimit()
    {
        var store = new MemoryStore();
        var blob = store[(await store.WriteAsync("hello\n"u8.ToArray(), CancellationToken.None)).Hash];
        var source = TreeSource.Source(TreeSource.BlobFile("large.txt", 128L * 1024L * 1024L + 1L, blob));
        await using var fileSystem = new RgTestHost(source);

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--files", "/")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/large.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_UsesLiveMemoryInsteadOfCumulativeInputSize()
    {
        var store = new MemoryStore();
        var blob = store[(await store.WriteAsync("hello\n"u8.ToArray(), CancellationToken.None)).Hash];
        var source = TreeSource.Source(
            TreeSource.BlobFile("file-0.txt", 110L * 1024L * 1024L, blob),
            TreeSource.BlobFile("file-1.txt", 110L * 1024L * 1024L, blob),
            TreeSource.BlobFile("file-2.txt", 110L * 1024L * 1024L, blob),
            TreeSource.BlobFile("file-3.txt", 110L * 1024L * 1024L, blob),
            TreeSource.BlobFile("file-4.txt", 110L * 1024L * 1024L, blob));
        await using var fileSystem = new RgTestHost(source);

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "hello", "/")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Concat(Enumerable.Range(0, 5).Select(i => $"/file-{i}.txt:hello\n")), fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_SearchesSmallBlobFile()
    {
        var store = new MemoryStore();
        var blob = store[(await store.WriteAsync("alpha\nneedle\n"u8.ToArray(), CancellationToken.None)).Hash];
        var source = TreeSource.Source(TreeSource.BlobFile("small.txt", "alpha\nneedle\n"u8.ToArray().Length, blob));
        await using var fileSystem = new RgTestHost(source);

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "needle", "/small.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("needle\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_SearchesLargeBlobFile()
    {
        var store = new MemoryStore();
        var content = new byte[1024 * 1024 + 16];
        Array.Fill(content, (byte)'a');
        content[^7] = (byte)'n';
        content[^6] = (byte)'e';
        content[^5] = (byte)'e';
        content[^4] = (byte)'d';
        content[^3] = (byte)'l';
        content[^2] = (byte)'e';
        content[^1] = (byte)'\n';
        var blob = store[(await store.WriteAsync(content, CancellationToken.None)).Hash];
        var source = TreeSource.Source(TreeSource.BlobFile("large.txt", content.Length, blob));
        await using var fileSystem = new RgTestHost(source);

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "--files-with-matches", "needle", "/large.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/large.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_FilePatternSearchesLargeBlobFile()
    {
        var store = new MemoryStore();
        var content = new byte[1024 * 1024 + 16];
        Array.Fill(content, (byte)'a');
        content[^7] = (byte)'n';
        content[^6] = (byte)'e';
        content[^5] = (byte)'e';
        content[^4] = (byte)'d';
        content[^3] = (byte)'l';
        content[^2] = (byte)'e';
        content[^1] = (byte)'\n';
        var blob = store[(await store.WriteAsync(content, CancellationToken.None)).Hash];
        var source = TreeSource.Source(TreeSource.BlobFile("large.txt", content.Length, blob));
        await using var fileSystem = new RgTestHost(source);
        await fileSystem.AddFileAsync("/patterns.txt", "needle\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "--files-with-matches", "-f", "/patterns.txt", "/large.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/large.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }
}
