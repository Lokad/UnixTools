using Lokad.UnixTools.Files;
using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public partial class GrepTests
{
    [Theory]
    [InlineData("red|blue", "2\n")]
    [InlineData("red|", "4\n")]
    [InlineData("red|b.ue", "3\n")]
    public async Task ExtendedCountDistinguishesLiteralAlternativesAndExpressions(string expression, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("red blue\nblue\nbXue\nother");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "-Ec", expression)));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task FixedLiteralSkipsPreserveContextAndOffsetsAcrossWindows()
    {
        var host = new MockFileSystem();
        var prefix = string.Concat(Enumerable.Repeat("x\n", 32766));
        host.SetStandardInput(prefix + "a\nhit here\nz\n");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "-Fnb", "-C1", "hit")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("32767-65532-a\n32768:65534:hit here\n32769-65543-z\n", host.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_SkipsSpecialDirectoryEntriesAndSearchesRegularFiles()
    {
        var files = new MockFileSystem();
        files.AddFile("/dir/regular", "match\n");
        var host = new TestOperationVisitor([]) { RecordAppends = true, FileHost = files };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        host.EnqueueDirectoryEntries([
            new DirectoryEntry("special", FilePathKind.Other),
            new DirectoryEntry("block", FilePathKind.BlockDevice),
            new DirectoryEntry("character", FilePathKind.CharacterDevice),
            new DirectoryEntry("fifo", FilePathKind.Fifo),
            new DirectoryEntry("socket", FilePathKind.Socket),
            new DirectoryEntry("regular", FilePathKind.File)]);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", "-r", "match", "/dir")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal([new FilePathLookup(new ShellPath("/dir"), FileLinkFollowing.Follow)], host.DirectoryListingRequests);
        Assert.Equal("/dir/regular:match\n", Utf8Text.Decode(Assert.Single(host.Appends).Content));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Grep_DirectoryListingFailurePreservesSiblingOutputAndErrorStatus(bool silent)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/dir/failed");
        fileSystem.AddFile("/dir/good.txt", "match\n");
        fileSystem.BeforeListDirectory = path =>
        {
            if (path.Path == "/dir/failed")
                fileSystem.AddFile("/dir/failed", "replacement");
        };
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", silent ? "-rs" : "-r", "match", "/dir")));

        Assert.Equal(2, await tool.ExecuteAsync(fileSystem, CancellationToken.None));

        Assert.Equal("/dir/good.txt:match\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(silent ? "" : "grep: /dir/failed: Not a directory\n", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public void Grep_TryParse_ReturnsNullWhenNotGrep()
    {
        var invocation = BuildInvocation("cat", "/file.txt");
        Assert.Null(SearchTestTools.ParseGrep(invocation));
    }

    [Fact]
    public async Task Grep_FindsMatchInFile()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "hello world\nbye\n");

        var invocation = BuildInvocation("grep", "world", "/file.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("hello world\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_NoMatchReturnsOne()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "hello\n");

        var invocation = BuildInvocation("grep", "world", "/file.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_QuietSuppressesOutputAndReturnsMatchStatus()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "hello world\nbye\n");

        var invocation = BuildInvocation("grep", "-q", "world", "/file.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_LongQuietSuppressesOutputAndReturnsNoMatchStatus()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "hello\n");

        var invocation = BuildInvocation("grep", "--quiet", "world", "/file.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_QuietOverridesCountOutput()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "match\nmatch\n");

        var invocation = BuildInvocation("grep", "-q", "-c", "match", "/file.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_LineNumbersIncludeLineIndex()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "first\nsecond\n");

        var invocation = BuildInvocation("grep", "-n", "second", "/file.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("2:second\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_DuplicateLineNumberOptionsAreIdempotent()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "first\nsecond\n");

        var invocation = BuildInvocation("grep", "-n", "second", "-n", "/file.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("2:second\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_LineNumberPatternAfterGroupedRegexpOptionIsPreserved()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "-n\nother\n");

        var invocation = BuildInvocation("grep", "-n", "-ve", "-n", "/file.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("2:other\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_DuplicateLineNumberInsideGroupedOptionsIsIdempotent()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("needle\n");

        var invocation = BuildInvocation("grep", "-n", "-Hnn", "needle");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("(standard input):1:needle\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_GroupedAttachedRegexpValueIsAccepted()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("needle\nother\n");

        var invocation = BuildInvocation("grep", "-nveneedle");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("2:other\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-vA1", "needle")]
    [InlineData("-vm1", "needle")]
    [InlineData("-vf/patterns", "/file.txt")]
    public void Grep_GroupedAttachedValueOptionsAreAccepted(string option, string operand)
    {
        var invocation = BuildInvocation("grep", option, operand);

        Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));
    }

    [Fact]
    public async Task Grep_LineNumberAfterPatternIsParsedAsOption()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "first\nsecond\n");

        var invocation = BuildInvocation("grep", "second", "-n", "/file.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("2:second\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_DuplicateLongLineNumberOptionsAreIdempotent()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "first\nsecond\n");

        var invocation = BuildInvocation(
            "grep",
            "--line-number",
            "second",
            "--line-number",
            "/file.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("2:second\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_ListFilesOnlyOutputsPath()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "match\n");

        var invocation = BuildInvocation("grep", "-l", "match", "/file.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/file.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-Ec", "3\n")]
    [InlineData("-Evc", "2\n")]
    public async Task RegexCountCombinesBufferedAndSplitRecords(string option, string expected)
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = 20 };
        host.AddFile("/input", "a\nred red\nblue\n---red\nblue");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", option,
            "^red|blue$", "/input")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Grep_CountOutputsSelectedLineCount()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "match\nother\nmatch\n");

        var invocation = BuildInvocation("grep", "-c", "match", "/file.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("2\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_LongCountOutputsSelectedLineCount()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "match\nother\nmatch\n");

        var invocation = BuildInvocation("grep", "--count", "match", "/file.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("2\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_CountPrefixesFilenamesForMultipleInputs()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/a.txt", "match\n");
        fileSystem.AddFile("/b.txt", "other\n");

        var invocation = BuildInvocation("grep", "-c", "match", "/a.txt", "/b.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/a.txt:1\n/b.txt:0\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_IgnoreCaseMatches()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "Hello\n");

        var invocation = BuildInvocation("grep", "-i", "hello", "/file.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("Hello\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_LongIgnoreCaseMatches()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "Hello\n");

        var invocation = BuildInvocation("grep", "--ignore-case", "hello", "/file.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("Hello\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_WordMatchRequiresBoundaries()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "Sample.Text\nSample.TextX\n");

        var invocation = BuildInvocation("grep", "-w", "Sample.Text", "/file.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("Sample.Text\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_InvertMatchOutputsNonMatchingLines()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "match\nother\n");

        var invocation = BuildInvocation("grep", "-v", "match", "/file.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("other\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_LongInvertMatchOutputsNonMatchingLines()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "match\nother\n");

        var invocation = BuildInvocation("grep", "--invert-match", "match", "/file.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("other\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_FixedStringOptionAccepted()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "alpha\nbeta\n");

        var invocation = BuildInvocation("grep", "-F", "alpha", "/file.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("alpha\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_ExtendedRegexpOptionAccepted()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "alpha\nbeta\n");

        var invocation = BuildInvocation("grep", "-E", "alpha", "/file.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("alpha\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_ConflictingMatchersReturnTwo()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "alpha\n");

        var invocation = BuildInvocation("grep", "-E", "-F", "alpha", "/file.txt");
        var tool = Assert.IsType<Error>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Equal("grep: conflicting matchers specified\n", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Grep_IgnoreBinaryOptionAccepted()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "alpha\n");

        var invocation = BuildInvocation("grep", "-I", "alpha", "/file.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("alpha\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_LongFixedStringsOptionAccepted()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "alpha\nbeta\n");

        var invocation = BuildInvocation("grep", "--fixed-strings", "alpha", "/file.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("alpha\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_FixedPatternFileSearchesSmallPatternFile()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/patterns.txt", "ord-002\nsku-999\n");
        fileSystem.AddFile("/orders2025.tsv", "ord-001\nord-002\nsku-123\nsku-999\n");

        var invocation = BuildInvocation("grep", "-F", "-f", "/patterns.txt", "/orders2025.tsv");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("ord-002\nsku-999\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, fileSystem.OpenFileCount);
    }

    [Fact]
    public async Task Grep_LongPatternFileOptionSearchesFixedStrings()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/patterns.txt", "needle\n");
        fileSystem.AddFile("/file.txt", "hay\nneedle\n");

        var invocation = BuildInvocation("grep", "--fixed-strings", "--file", "/patterns.txt", "/file.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("needle\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_MissingPatternFileReturnsTwoAndError()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/orders2025.tsv", "ord-002\n");

        var invocation = BuildInvocation("grep", "-F", "-f", "/missing-patterns.txt", "/orders2025.tsv");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(
            "grep: /missing-patterns.txt: No such file or directory\n",
            fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Grep_UnreadablePatternFileReturnsTwoAndError()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/patterns.txt", "ord-002\n");
        fileSystem.AddReadOpenError("/patterns.txt", "Permission denied\n");
        fileSystem.AddFile("/orders2025.tsv", "ord-002\n");

        var invocation = BuildInvocation("grep", "-F", "-f", "/patterns.txt", "/orders2025.tsv");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("grep: /patterns.txt: Permission denied\n", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Grep_ExtendedRegexpPatternFileUsesExistingRegexPath()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/patterns.txt", "alph(a|x)\nbeta\n");
        fileSystem.AddFile("/file.txt", "alpha\nalphz\nbeta\n");

        var invocation = BuildInvocation("grep", "-E", "-f", "/patterns.txt", "/file.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("alpha\nbeta\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_InvalidRegexpPatternFileReturnsTwo()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/patterns.txt", "[\n");
        fileSystem.AddFile("/file.txt", "alpha\n");

        var invocation = BuildInvocation("grep", "-f", "/patterns.txt", "/file.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.StartsWith("grep: invalid regular expression: ", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Grep_LongExtendedRegexpOptionAccepted()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "alpha\nbeta\n");

        var invocation = BuildInvocation("grep", "--extended-regexp", "alpha", "/file.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("alpha\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_RecursiveTraversalIncludesFilenames()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/dir/sub");
        fileSystem.AddFile("/dir/a.txt", "hi\n");
        fileSystem.AddFile("/dir/sub/b.txt", "hi\n");

        var invocation = BuildInvocation("grep", "-r", "hi", "/dir");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        var output = fileSystem.GetOutput(FileDescriptor.StdOut);
        Assert.Equal(0, exitCode);
        Assert.Contains("/dir/a.txt:hi\n", output);
        Assert.Contains("/dir/sub/b.txt:hi\n", output);
    }

    [Fact]
    public async Task Grep_RecursiveLongFlagTraversesDirectory()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/dir/sub");
        fileSystem.AddFile("/dir/sub/file.txt", "hi\n");

        var invocation = BuildInvocation("grep", "--recursive", "hi", "/dir");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/dir/sub/file.txt:hi\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_ShortRTraversesDirectory()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/dir/sub");
        fileSystem.AddFile("/dir/sub/file.txt", "hi\n");

        var invocation = BuildInvocation("grep", "-R", "hi", "/dir");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/dir/sub/file.txt:hi\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_ExcludeDirectorySkipsMatches()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/dir/sub");
        fileSystem.AddFile("/dir/a.txt", "hi\n");
        fileSystem.AddFile("/dir/sub/b.txt", "hi\n");

        var invocation = BuildInvocation("grep", "-r", "--exclude-dir=sub", "hi", "/dir");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/dir/a.txt:hi\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_ExcludeDirLongFlagSkipsDirectory()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/dir/skip");
        fileSystem.AddFile("/dir/skip/file.txt", "hit\n");

        var invocation = BuildInvocation("grep", "--recursive", "--exclude-dir=skip", "hit", "/dir");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_MissingFileReturnsTwoAndError()
    {
        var fileSystem = new MockFileSystem();

        var invocation = BuildInvocation("grep", "needle", "/missing.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Equal("grep: /missing.txt: No such file or directory\n", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Grep_DirectoryWithoutRecursiveReturnsTwo()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddDirectory("/dir");

        var invocation = BuildInvocation("grep", "needle", "/dir");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Equal("grep: /dir: Is a directory\n", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Grep_ReadsFromStandardInputWhenNoPaths()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("needle\nother\n");

        var invocation = BuildInvocation("grep", "needle");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("needle\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_WithFilenameFlagPrefixesInputName()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("needle\n");

        var invocation = BuildInvocation("grep", "-H", "needle");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("(standard input):needle\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_LongLineNumberFlagEmitsLineNumbers()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "first\nsecond\n");

        var invocation = BuildInvocation("grep", "--line-number", "second", "/file.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("2:second\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_LongWithFilenamePrefixesInputName()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("needle\n");

        var invocation = BuildInvocation("grep", "--with-filename", "needle");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("(standard input):needle\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_LongFilesWithMatchesOutputsPathOnly()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "match\n");

        var invocation = BuildInvocation("grep", "--files-with-matches", "match", "/file.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("/file.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_MaxCountShortOptionLimitsMatchesPerFile()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "match1\nmatch2\nmatch3\n");

        var invocation = BuildInvocation("grep", "-m", "2", "match", "/file.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("match1\nmatch2\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_MaxCountLongOptionLimitsMatchesPerFile()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "match1\nmatch2\nmatch3\n");

        var invocation = BuildInvocation("grep", "--max-count=1", "match", "/file.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("match1\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_GroupedShortOptionsAreApplied()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("needle\n");

        var invocation = BuildInvocation("grep", "-nH", "needle");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("(standard input):1:needle\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_DoubleDashStopsOptionParsing()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "-n\n");

        var invocation = BuildInvocation("grep", "--", "-n", "/file.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("-n\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_ExcludeFileSkipsMatch()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/skip.txt", "match\n");

        var invocation = BuildInvocation("grep", "--exclude=skip.txt", "match", "/skip.txt");
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Grep_InvalidOptionReturnsTwo()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "match\n");

        var invocation = BuildInvocation("grep", "-J", "match", "/file.txt");
        var tool = Assert.IsType<Error>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Equal("grep: unknown short option `-J`\n", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Grep_InvalidLongOptionReturnsTwo()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "match\n");

        var invocation = BuildInvocation("grep", "--nope", "match", "/file.txt");
        var tool = Assert.IsType<Error>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Equal("grep: unknown option `--nope`\n", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Grep_InvalidLongOptionWithValueReturnsTwo()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "match\n");

        var invocation = BuildInvocation("grep", "--nope=value", "match", "/file.txt");
        var tool = Assert.IsType<Error>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Equal("grep: unknown option `--nope`\n", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Grep_MaxCountMissingValueReturnsTwo()
    {
        var fileSystem = new MockFileSystem();

        var invocation = BuildInvocation("grep", "-m", "match");
        var tool = Assert.IsType<Error>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Equal("grep: invalid value `match` for `-m`\n", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Grep_MaxCountInvalidValueReturnsTwo()
    {
        var fileSystem = new MockFileSystem();

        var invocation = BuildInvocation("grep", "--max-count=nope", "match");
        var tool = Assert.IsType<Error>(SearchTestTools.ParseGrep(invocation));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Equal("grep: invalid value `nope` for `--max-count`\n", fileSystem.GetOutput(FileDescriptor.StdErr));
    }
}
