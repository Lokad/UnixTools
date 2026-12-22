using System.Text.Json;
using Lokad.ContentAddr;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Tools.Rg;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    private const string BinaryAtThree = "binary file matches (found \"\\0\" byte around offset 3)\n";

    [Theory]
    [InlineData("x\na\0", "-", "-B1", 1, "")]
    [InlineData("x\na\0", "f", "-B1", 1, "")]
    [InlineData("x\na\0", "-", "-n -m1 -C1", 1, "")]
    [InlineData("x\na\0", "-", "-C0", 0, BinaryAtThree)]
    [InlineData("x\na\0", "-", "-A1", 0, BinaryAtThree)]
    [InlineData("x\na\0", "-", "-a -C1", 0, "x\na\0\n")]
    [InlineData("x\na\0", "-", "-B1 -c", 0, "1\n")]
    [InlineData("x\0a\n", "-", "-B1", 1, "")]
    [InlineData("x\0a\n", "f", "-B1", 0, "binary file matches (found \"\\0\" byte around offset 1)\n")]
    [InlineData("a\nx\0b\na\0xx\n", "-", "-A0 -C1", 0, "a\n--\n" + BinaryAtThree)]
    [InlineData("a\nx\0b\na\0xx\n", "-", "-C1 -A0", 0, "a\n--\n" + BinaryAtThree)]
    [InlineData("a\nx\0b\na\0xx\n", "-", "-B1", 0, "a\n--\n" + BinaryAtThree)]
    [InlineData("a\nx\0b\na\0xx\n", "f", "-B1", 0, BinaryAtThree)]
    [InlineData("a\nx\0b\na\0xx\n", "-", "-B1 --context-separator=K", 0, "a\nK\n" + BinaryAtThree)]
    [InlineData("a\nx\0b\na\0xx\n", "-", "-B1 --no-context-separator", 0, "a\n" + BinaryAtThree)]
    [InlineData("a\nx\0b\na\0xx\n", "-", "-B2", 0, "a\n" + BinaryAtThree)]
    [InlineData("a\nx\0b\na\0xx\n", "-", "-C1", 0, "a\n" + BinaryAtThree)]
    public async Task BinaryContextPrecedesMatchNotification(string content, string path, string flags,
        int status, string expected)
    {
        var host = new MockFileSystem();
        if (path == "-")
            host.SetStandardInput(content);
        else
            host.AddFile("/f", content);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", ["-F", .. flags.Split(' '), "a", path])));
        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("x\0a\n", "f", "-v", 1, "")]
    [InlineData("x\0a\n", "f", "-vc", 1, "")]
    [InlineData("x\0a\n", "f", "-vU", 1, "")]
    [InlineData("x\0a\n", "-", "-vc", 0, "1\n")]
    [InlineData("a\na\0a\n", "f", "-c", 0, "2\n")]
    [InlineData("a\na\0a\n", "-", "-c", 0, "3\n")]
    [InlineData("a\n\0", "f", "-F", 0, "binary file matches (found \"\\0\" byte around offset 2)\n")]
    [InlineData("a\n\0", "-", "-F", 0, "binary file matches (found \"\\0\" byte around offset 2)\n")]
    [InlineData("a\nx\0b\n", "f", "--encoding=utf-8", 0, "a\nbinary file matches (found \"\\0\" byte around offset 3)\n")]
    [InlineData("a\nx\0b\n", "-", "-F", 0, "a\nbinary file matches (found \"\\0\" byte around offset 3)\n")]
    [InlineData("a\nx\0b\n", "f", "-F", 0, "binary file matches (found \"\\0\" byte around offset 3)\n")]
    [InlineData("a\nx\0b\n", "-", "-m1", 0, "a\n")]
    [InlineData("a\nx\0b\n", "f", "--encoding=none", 0, "binary file matches (found \"\\0\" byte around offset 3)\n")]
    [InlineData("aa\nx\0b\n", "-", "-n", 0, "1:aa\nbinary file matches (found \"\\0\" byte around offset 4)\n")]
    [InlineData("aaa\nx\0b\n", "-", "-n", 0, "binary file matches (found \"\\0\" byte around offset 5)\n")]
    public async Task Rg_BinarySelectionAndRenderingDependOnSource(string content, string path, string option,
        int status, string expected)
    {
        var host = new MockFileSystem();
        if (path == "-")
            host.SetStandardInput(content);
        else
            host.AddFile("/f", content);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", option, "a", path)));

        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("binary file matches (found \"\\0\" byte around offset 7)\n", "-F")]
    [InlineData("<stdin>: binary file matches (found \"\\0\" byte around offset 7)\n", "-H0")]
    [InlineData("binary file matches (found \"\\0\" byte around offset 7)\n", "-U")]
    [InlineData("3\n", "-c")]
    [InlineData("3\n", "-cU")]
    [InlineData("2\n", "-ca")]
    [InlineData("hit\nhit\0hit\n", "-a")]
    [InlineData("hit\nhit\0hit\n", "-Ua")]
    [InlineData("<stdin>\n", "-l")]
    public async Task Rg_StdinBinaryProbeUsesTheBorrowedWindow(string expected, string option)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("hit\nhit\0hit\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", option, "hit", "-")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(0, "binary file matches (found \"\\0\" byte around offset 4)\n", "d/file")]
    [InlineData(1, "", "d")]
    [InlineData(1, "", "d", "-U")]
    [InlineData(1, "", "d", "--include-zero", "-c")]
    [InlineData(0, "", "d", "--files-without-match")]
    [InlineData(0, "d/file: binary file matches (found \"\\0\" byte around offset 4)\n", "d", "--binary")]
    [InlineData(0, "d/file: binary file matches (found \"\\0\" byte around offset 4)\n", "d", "-uuu")]
    [InlineData(0, "d/file:head\0hit\n", "d", "-a")]
    [InlineData(0, "d/file:hit\n\0", "d", "--null-data")]
    [InlineData(1, "", "d", "-a", "--no-binary")]
    public async Task Rg_NulInUnclassifiedFileRespectsOriginAndMode(int status, string output,
        string path, params string[] options)
    {
        var host = new MockFileSystem();
        host.AddFile("/d/file", "head\0hit\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", [.. options, "-F", "hit", path])));

        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("a.cs\nb.txt\n", "-g", "*.{cs,txt}")]
    [InlineData("a.cs\nb.txt\n", "-g*.{c{s,ss},txt}")]
    [InlineData("a.cs\nb.txt\n", "--iglob=*.{CS,TXT}")]
    [InlineData("a.cs\n", "--glob=*.{cs,}")]
    [InlineData("b.txt\n", "-g*.{cs,txt}", "-G*.cs")]
    [InlineData("b.txt\nc.log\n", "--glob-not=*.cs")]
    [InlineData("b.txt\nc.log\n", "-G*.cs", "-G", "*.cs")]
    [InlineData("a.cs\n", "-G!*.cs")]
    [InlineData("", "-g*.txt", "-G*.txt")]
    [InlineData("b.txt\n", "-G*.txt", "--glob=*.txt")]
    [InlineData("", "-G*.txt", "--glob=*.txt", "-G*.txt")]
    [InlineData("b.txt\n", "--iglob=*.TXT", "-G*.txt")]
    [InlineData("a.cs\nb.txt\n", "--type-add", "test:*.{cs,txt}", "-ttest")]
    public async Task Rg_GlobAlternativesKeepThePositionOfTheSelector(string expected, params string[] arguments)
    {
        var host = new MockFileSystem();
        foreach (var name in new[] { "a.cs", "b.txt", "c.log" })
            host.AddFile("/" + name, "hit");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", ["--files", "--sort=path", .. arguments])));

        Assert.Equal(expected.Length == 0 ? 1 : 0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(@"*.\{cs,txt\}", "a.{cs,txt}")]
    [InlineData(@"*.{cs\,txt,xml}", "a.cs,txt")]
    [InlineData(@"*.{cs,\*}", "a.*")]
    [InlineData("*.[{]cs", "a.{cs")]
    public async Task Rg_EscapedGlobCharactersRemainLiteral(string pattern, string name)
    {
        var host = new MockFileSystem();
        host.AddFile("/" + name, "");
        host.AddFile("/a.txt", "");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--files", "-g", pattern)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(name + "\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("*.{cs")]
    [InlineData("*.cs}")]
    [InlineData("*.[ct")]
    [InlineData("*.cs\\")]
    [InlineData("{x,y}{x,y}{x,y}{x,y}{x,y}{x,y}{x,y}{x,y}{x,y}{x,y}{x,y}{x,y}")]
    public async Task Rg_BadGlobFailsBeforeReadingIgnoreFilesOrTraversal(string glob)
    {
        var host = new MockFileSystem();
        host.BeforeListDirectory = _ => Assert.Fail("Bad glob reached directory traversal.");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--files", "--ignore-file", "missing", "-g", glob)));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Contains("glob", host.GetOutput(FileDescriptor.StdErr));
        Assert.DoesNotContain("missing", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("M.TXT\nx.txt\n", "--iglob", "*.txt", "-g", "!*.TXT")]
    [InlineData("M.TXT\nx.txt\n", "--iglob=*.txt", "--iglob", "!z*")]
    [InlineData("x.txt\n", "--iglob=*.txt", "--iglob", "!m.*")]
    [InlineData("M.TXT\nx.txt\n", "-g*.txt", "--glob-case-insensitive")]
    [InlineData("x.txt\n", "--glob-case-insensitive", "-g*.txt", "--no-glob-case-insensitive")]
    [InlineData("M.TXT\n", "--iglob", "/[m].txt")]
    [InlineData("é\n", "--iglob", "é")]
    [InlineData("É\né\n", "-g", "??")]
    public async Task Rg_GlobGroupsUseAsciiCaseAndByteWildcards(string expected, params string[] arguments)
    {
        var host = new MockFileSystem();
        foreach (var name in new[] { "M.TXT", "x.txt", "É", "é" })
            host.AddFile("/" + name, "hit");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", ["--files", .. arguments])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("ab\n", "-Fxx", "-e", "a", "-e", "ab")]
    [InlineData("ab\n", "--line-regexp", "a|ab")]
    [InlineData("ab\n", "-Px", "-e", "a", "-e", "ab")]
    [InlineData("ab\n", "-FxUo", "-e", "a", "-e", "ab")]
    [InlineData("ab\n", "-xUo", "a|ab")]
    [InlineData("1\n", "-xco", "a|ab")]
    [InlineData("ab\n\n", "-Fx", "-e", "", "-e", "ab")]
    [InlineData("ab\nab \nab\r\n", "-Fxw", "ab")]
    [InlineData("ab\n", "-Fw", "--line-regexp", "ab")]
    [InlineData("Été\n", "-Fix", "-e", "é", "-e", "été")]
    [InlineData("ab\nÉté\n", "-FxU", "ab\nÉté")]
    public async Task Rg_WholeLineConstrainsEachAlternative(string expected, params string[] arguments)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("ab\nÉté\nab \nab\r\n\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", [.. arguments, "-"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(0, "empty\nmiss\n", "--files-without-match", "hit", "match", "empty", "miss")]
    [InlineData(0, "empty\0miss\0", "-l0", "--files-without-match", "hit", "match", "empty", "miss")]
    [InlineData(0, "match\n", "--files-without-match", "-l", "hit", "match", "empty", "miss")]
    [InlineData(1, "", "--files-without-match", "hit", "match")]
    [InlineData(0, "<stdin>\n", "--files-without-match", "hit", "-")]
    [InlineData(0, "match\n", "-vU", "--files-without-match", "hit", "match", "miss")]
    [InlineData(0, "", "-q", "--files-without-match", "hit", "match", "miss")]
    [InlineData(1, "", "-m0", "--files-without-match", "hit", "miss")]
    [InlineData(1, "0\n", "--include-zero", "-c", "hit", "miss")]
    [InlineData(1, "", "--include-zero", "--no-include-zero", "-c", "hit", "empty")]
    [InlineData(1, "<stdin>:0\n", "--include-zero", "--count-matches", "-H", "hit", "-")]
    [InlineData(0, "empty:0\nmatch:1\n", "-Uc", "--include-zero", "hit", "empty", "match")]
    [InlineData(0, "", "--files", "-q", "miss")]
    [InlineData(1, "", "--files", "-g*.txt", ".")]
    public async Task Rg_FileSelectionAndZeroCounts(int status, string output, params string[] arguments)
    {
        var host = new MockFileSystem();
        host.AddFile("/match", "hit\n");
        host.AddFile("/empty", "");
        host.AddFile("/miss", "other\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", ["-F", .. arguments])));

        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rg_RejectsUnboundedCompiledGlobInput(bool tooMany)
    {
        var pattern = tooMany ? "*" : new string('λ', SearchPatternLoader.MaximumBytes / 4 + 1);
        var count = tooMany ? SearchPatternLoader.MaximumCount + 1 : 2;
        var arguments = Enumerable.Repeat(new[] { "-g", pattern }, count).SelectMany(pair => pair)
            .Concat(["--files", "/"]).ToArray();
        var host = new MockFileSystem();
        host.BeforeListDirectory = _ => Assert.Fail("Oversized globs must fail before host traversal.");
        var tool = Assert.IsType<Error>(SearchTestTools.ParseRg(BuildInvocation("rg", arguments)));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("rg: glob patterns exceed the limit of 1MiB or 4096 patterns\n", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rg_PrunesExcludedDirectoriesBeforeListing(bool listFiles)
    {
        var host = new MockFileSystem();
        host.AddFile("/vendor/ignored.txt", "hello\n");
        host.AddFile("/source.txt", "hello\n");
        var listed = new List<string>();
        host.BeforeListDirectory = path => listed.Add(path.Path);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            "-g", "!vendor/", "-g", "/source.txt", listFiles ? "--files" : "hello", "/")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(listFiles ? "/source.txt\n" : "/source.txt:hello\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.DoesNotContain("/vendor", listed);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Rg_BinarySummariesUseEveryReadPath(bool buffered, bool knownSize)
    {
        var host = new MockFileSystem { PreparedReadsAreBuffered = buffered, PreparedReadSizeKnown = knownSize };
        host.AddFile("/asset.png", "head\0needle\nprivate payload\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "needle", "/asset.png")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("binary file matches (found \"\\0\" byte around offset 4)\n",
            host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rg_BinarySummaryPreservesOutputFailure(bool buffered)
    {
        var host = new MockFileSystem { PreparedReadsAreBuffered = buffered, PreparedReadSizeKnown = false,
            AppendError = new OperationError("Write failed\n") };
        host.AddFile("/asset.png", "needle\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "needle", "/asset.png")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-U")]
    public async Task Rg_BinaryJsonEscapesPaths(string option)
    {
        var host = new MockFileSystem();
        const string Path = "/asset \"é\".png";
        host.AddFile(Path, "head\0needle\n");
        string[] options = option.Length == 0 ? [] : [option];
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", ["--json-flat", ..options, "needle", Path])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        using var json = JsonDocument.Parse(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("binary_match", json.RootElement.GetProperty("type").GetString());
        Assert.Equal(Path, json.RootElement.GetProperty("path").GetString());
        Assert.Equal(4, json.RootElement.GetProperty("nul_offset").GetInt64());
    }

    [Fact]
    public async Task Rg_SkipsDiscoveredBinaryBeforeResolvingOrApplyingSizeLimits()
    {
        var store = new MemoryStore();
        var blob = new ObservedBlob(store[(await store.WriteAsync("hello\n"u8.ToArray(), CancellationToken.None)).Hash],
            delayOpen: false);
        await using var host = new RgTestHost(TreeSource.Source(TreeSource.BlobFile("huge.PNG", 200L * 1024 * 1024, blob)));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "hello", "/")));

        Assert.Equal(1, await tool.ExecuteAsync(host.Host, CancellationToken.None));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, blob.OpenCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rg_BinaryPartialReadKeepsFailureAndClosesInput(bool multiline)
    {
        var prefix = "head\0needle\n"u8.ToArray();
        var stream = new SearchReadFailureStream(prefix, new IOException("read failed"));
        var store = new MemoryStore();
        var blob = new ObservedBlob(store[(await store.WriteAsync(prefix, CancellationToken.None)).Hash], false)
            { ContentStream = stream };
        await using var host = new RgTestHost(TreeSource.Source(TreeSource.BlobFile("asset.png", 100, blob)));
        string[] options = multiline ? ["-U"] : [];
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", [..options, "needle", "/asset.png"])));

        Assert.Equal(2, await tool.ExecuteAsync(host.Host, CancellationToken.None));
        Assert.Equal(multiline ? "" : "binary file matches (found \"\\0\" byte around offset 4)\n",
            host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("rg: /asset.png: read failed\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(1, stream.CloseCalls);
    }
}
