using System.Text;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.ContentAddr;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tools.Rg;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    [Theory]
    [InlineData("-C", "-0")]
    [InlineData("-A", "-0")]
    [InlineData("-B", "-0")]
    public async Task Rg_ConsumesSeparateSignedZeroContextCounts(string option, string value)
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", "alpha\nbeta\nalpha\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", option, value, "alpha", "/file.txt")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Equal("/file.txt:alpha\n/file.txt:alpha\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_ConsumesSeparateSignedZeroMatchLimit()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", "alpha\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-m", "-0", "alpha", "/file.txt")));

        Assert.Equal(1, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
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
        var fileSystem = new RgTestHost();
        var tool = Assert.IsType<global::Lokad.UnixTools.Tools.Error>(SearchTestTools.ParseRg(BuildInvocation("rg", option, "-😀", "alpha", "/file.txt")));

        Assert.Equal(2, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("-😀", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_FindsMatch()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", "hello\nworld\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "hello", "/file.txt")));
        await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal("/file.txt:hello\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_LineNumbers()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", "a\nb\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-n", "b", "/file.txt")));
        await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal("/file.txt:2:b\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_NoLineNumberDisablesLineNumbers()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", "a\nb\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-n", "--no-line-number", "b", "/file.txt")));
        await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal("/file.txt:b\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_NoLineNumber_ShortOption()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", "a\nb\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-n", "-N", "b", "/file.txt")));
        await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal("/file.txt:b\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_FilePatternSearchesSmallPatternFile()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/patterns.txt", "foo\nbar\n");
        fileSystem.AddFile("/orders2025.tsv", "foo\nbaz\nbar\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-N", "-f", "/patterns.txt", "/orders2025.tsv")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/orders2025.tsv:foo\n/orders2025.tsv:bar\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_FilePatternMissingFileReturnsTwo()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", "foo\n");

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
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/patterns.txt", "(\n");
        fileSystem.AddFile("/file.txt", "foo\n");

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
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", "hello\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--no-heading", "hello", "/file.txt")));
        await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal("/file.txt:hello\n", fileSystem.GetOutput(FileDescriptor.StdOut));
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
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", "hit\nmiss\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-v", "hit", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/file.txt:miss\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_LongInvertMatchOutputsNonMatchingLines()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", "hit\nmiss\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--invert-match", "hit", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/file.txt:miss\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_QuietSuppressesOutputAndReturnsMatchStatus()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", "hello\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-q", "hello", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_LongQuietSuppressesOutputAndReturnsNoMatchStatus()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", "hello\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--quiet", "missing", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_OnlyMatchingOutputsEachMatch()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", "foo123bar456\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-o", "[0-9]+", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/file.txt:123\n/file.txt:456\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_LongOnlyMatchingOutputsEachMatch()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", "foo foo\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--only-matching", "-F", "foo", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/file.txt:foo\n/file.txt:foo\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_FilePatternOnlyMatchingUsesAllPatterns()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/patterns.txt", "foo\n[0-9]+\n");
        fileSystem.AddFile("/file.txt", "foo123bar\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-o", "-f", "/patterns.txt", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/file.txt:foo\n/file.txt:123\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_FilePatternFixedStringUsesLiteralPatterns()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/patterns.txt", "a.c\n");
        fileSystem.AddFile("/file.txt", "abc\na.c\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-F", "-f", "/patterns.txt", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/file.txt:a.c\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_IncompleteUnicodeEscapeFromShellShape_MatchesLiteralText()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", "displayName = \"\\uD83\"\n");

        var tool = SearchTestTools.ParseRg(
            BuildInvocation("rg", @"displayName\s*=.*(\uD83)", "/file.txt")) ?? throw new InvalidOperationException("rg did not parse.");
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/file.txt:displayName = \"\\uD83\"\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_MalformedDotNetRegex_ReturnsRgDiagnostic()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", "sample\n");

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
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", "smile \u263A\n");

        var tool = SearchTestTools.ParseRg(
            BuildInvocation("rg", @"\u263A", "/file.txt")) ?? throw new InvalidOperationException("rg did not parse.");
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/file.txt:smile \u263A\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_GlobIncludeExcludes()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/a.txt", "hello\n");
        fileSystem.AddFile("/b.log", "hello\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-g", "*.txt", "hello", "/")));
        await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal("/a.txt:hello\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_HiddenFilesRequireFlag()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/.hidden.txt", "hello\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "hello", "/")));
        await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));

        var hiddenFileSystem = new RgTestHost();
        hiddenFileSystem.AddFile("/.hidden.txt", "hello\n");

        var toolWithHidden = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--hidden", "hello", "/")));
        await toolWithHidden.ExecuteAsync(hiddenFileSystem.Host, CancellationToken.None);

        Assert.Equal("/.hidden.txt:hello\n", hiddenFileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_HiddenFiles_ShortOption()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/.hidden.txt", "hello\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-.", "hello", "/")));
        await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal("/.hidden.txt:hello\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_FilesWithMatches()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", "hello\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--files-with-matches", "hello", "/")));
        await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal("/file.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_FilePatternFilesWithMatches()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/patterns.txt", "hello\n");
        fileSystem.AddFile("/data/file.txt", "hello\n");
        fileSystem.AddFile("/data/other.txt", "bye\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "--files-with-matches", "-f", "/patterns.txt", "/data")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/data/file.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_FilePatternContextOutput()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/patterns.txt", "hit\n");
        fileSystem.AddFile("/file.txt", "before\nhit\nafter\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-C", "1", "-f", "/patterns.txt", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/file.txt-before\n/file.txt:hit\n/file.txt-after\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_FilesWithMatches_ShortOption()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", "hello\n");
        fileSystem.AddFile("/other.txt", "bye\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-l", "hello", "/")));
        await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal("/file.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_ListFiles()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", "hello\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--files", "/")));
        await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal("/file.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_ListFilesIgnoresMissingPatternFile()
    {
        var fileSystem = new RgTestHost();
        fileSystem.AddFile("/file.txt", "hello\n");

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
        var fileSystem = new RgTestHost();
        for (var index = 0; index < SearchTestTools.FileLimit + 1; index++)
        {
            fileSystem.AddFile($"/file-{index}.txt", "hello\n");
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
        var fileSystem = new RgTestHost(source);

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "hello", "/large.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/large.txt:hello\n", fileSystem.GetOutput(FileDescriptor.StdOut));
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
        var fileSystem = new RgTestHost();
        var path = "/foo" + extension;
        fileSystem.AddFile(path, "hello\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "hello", path)));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal($"{path}: binary file matches\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_ListFilesDoesNotApplySearchFileSizeLimit()
    {
        var store = new MemoryStore();
        var blob = store[(await store.WriteAsync("hello\n"u8.ToArray(), CancellationToken.None)).Hash];
        var source = TreeSource.Source(TreeSource.BlobFile("large.txt", 128L * 1024L * 1024L + 1L, blob));
        var fileSystem = new RgTestHost(source);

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
        var fileSystem = new RgTestHost(source);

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
        var fileSystem = new RgTestHost(source);

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "needle", "/small.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/small.txt:needle\n", fileSystem.GetOutput(FileDescriptor.StdOut));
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
        var fileSystem = new RgTestHost(source);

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
        var fileSystem = new RgTestHost(source);
        fileSystem.AddFile("/patterns.txt", "needle\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "--files-with-matches", "-f", "/patterns.txt", "/large.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/large.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    private static CommandInvocation BuildInvocation(string command, params string[] arguments) =>
        new(command, arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);

    private sealed class RgTestHost
    {
        public RgTestHost() : this(TreeSource.Empty())
        {
        }

        public RgTestHost(IFileTreeSource source)
        {
            Host = new BasicShellHost(source, StandardShellTools.Registry, store: new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.TextToolBytes));
        }

        public BasicShellHost Host { get; }

        public FileTree FileTree => Host.FileTree;

        public void AddFile(string path, string content)
        {
            EnsureParentDirectory(path);
            var descriptor = FileTree.OpenFileAsync(path, FileOpenMode.WriteTruncate, CancellationToken.None)
                .GetAwaiter()
                .GetResult();
            if (descriptor == null)
            {
                throw new InvalidOperationException($"Could not open {path} for writing.");
            }

            descriptor.WriteAsync(Encoding.UTF8.GetBytes(content), CancellationToken.None)
                .AsTask()
                .GetAwaiter()
                .GetResult();
            descriptor.CloseAsync(CancellationToken.None)
                .AsTask()
                .GetAwaiter()
                .GetResult();
        }

        public string GetOutput(FileDescriptor descriptor)
        {
            if (descriptor == FileDescriptor.StdOut)
            {
                return Host.StandardOutput.TextContent;
            }

            if (descriptor == FileDescriptor.StdErr)
            {
                return Host.StandardError.TextContent;
            }

            throw new ArgumentOutOfRangeException(nameof(descriptor));
        }

        private void EnsureParentDirectory(string path)
        {
            var slash = path.LastIndexOf('/');
            if (slash <= 0)
            {
                return;
            }

            FileTree.CreateDirectoryAsync(path[..slash], CancellationToken.None)
                .AsTask()
                .GetAwaiter()
                .GetResult();
        }
    }
}
