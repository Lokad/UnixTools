using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using ShellTreeTool = Lokad.UnixTools.Tools.Tree;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tests;

public sealed class TreeTests
{
    [Theory]
    [InlineData("-s", "└── [          3]  file\n")]
    [InlineData("-s --metafirst --metafirst", "[          3]  └── file\n")]
    [InlineData("-si --metafirst", "[          3]  file\n")]
    public async Task MetadataPositionPreservesBranchAndSize(string flags, string child)
    {
        var host = new MockFileSystem();
        host.AddFile("/d/file", "abc");
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(
            BuildInvocation("tree", ["--noreport", .. flags.Split(' '), "d"])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.EndsWith(child, host.GetOutput(FileDescriptor.StdOut));
    }


    [Theory]
    [InlineData("--gitignore", "d\na\nsub\nb\nc\n")]
    [InlineData("--gitignore --gitignore", "d\na\nsub\nb\nc\n")]
    [InlineData("--gitignore --ignore-case", "d\na\nsub\nb\n")]
    [InlineData("--gitignore --prune -P a", "d\na\n")]
    public async Task GitIgnoreRulesAreLocalAndNegationsTakePriority(string flags, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/.gitignore", "a\n");
        host.AddFile("/d/.gitignore", "b\n*.log\ncache/\nC\n");
        host.AddFile("/d/sub/.gitignore", "!b\nb\n");
        host.AddFile("/d/cache/entry", "");
        foreach (var name in new[] { "a", "b", "x.log", "sub/b", "sub/c", "sub/x.log" })
            host.AddFile("/d/" + name, "");
        var visited = new List<string>();
        host.BeforeListDirectory = path => visited.Add(path.Path);
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(BuildInvocation("tree",
            ["-i", "--noreport", .. flags.Split(' '), "d"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.DoesNotContain("/d/cache", visited);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-i", "d\na\n\n1 directory, 1 file\n")]
    [InlineData("-iJ", "[{\"type\":\"directory\",\"name\":\"d\",\"contents\":[{\"type\":\"file\",\"name\":\"a\"}]},{\"type\":\"report\",\"directories\":1,\"files\":1}]\n")]
    public async Task GitIgnorePrecedesLimitsAndPruningInBothFormats(string mode, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/d/.git/info/exclude", "secret\n");
        host.AddFile("/d/.gitignore", "/sub/nested\n");
        host.AddFile("/d/a", "");
        host.AddFile("/d/secret", "");
        host.AddFile("/d/sub/nested", "");
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(BuildInvocation("tree",
            mode, "--gitignore", "--filelimit=2", "--prune", "d")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task GitIgnoreReadFailureSkipsSubtreeAndReleasesMemory()
    {
        var memory = new MemoryGovernor(1024 * 1024);
        var host = new MockFileSystem { MemoryBudget = memory };
        host.AddFile("/d/.gitignore", "secret\n");
        host.AddReadOpenError("/d/.gitignore", "denied\n");
        host.AddFile("/d/secret", "private");
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(BuildInvocation("tree",
            "--noreport", "--gitignore", "d")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("d\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("d/.gitignore", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, memory.ReservedBytes);
    }

    [Fact]
    public async Task CompactJsonUsesPrunedChildrenEscapedNamesAndVisibleTotals()
    {
        var host = new MockFileSystem();
        host.AddFile("/d/é\"a", "123");
        host.AddDirectory("/d/empty");
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(
            BuildInvocation("tree", "-iJJ", "--prune", "d")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("""
            [{"type":"directory","name":"d","contents":[{"type":"file","name":"é\"a"}]},{"type":"report","directories":1,"files":1}]
            """ + "\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task JsonReportUsesFullNamesAndOmitsEmptyContentsAtDepthLimit()
    {
        var host = new MockFileSystem();
        host.AddFile("/d/s/a", "");
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(
            BuildInvocation("tree", "-JdfL1", "-o", "report", "d")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("""
            [
                {"type":"directory","name":"d","contents":[
                    {"type":"directory","name":"d/s"}
                ]}
            ,    {"type":"report","directories":2}
            ]
            """.ReplaceLineEndings("\n") + "\n", host.ReadFile("/report"));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-iJs", "2048")]
    [InlineData("-iJh", "\"2.0K\"")]
    public async Task JsonRootFileKeepsItsSizeAndErrorAnnotation(string flags, string size)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", new byte[2048]);
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(
            BuildInvocation("tree", flags, "--noreport", "a")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("[{\"type\":\"file\",\"name\":\"a\",\"size\":" + size
            + ",\"contents\":[{\"error\": \"error opening dir\"}]}]\n", host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-P a", "d\ns\nt\na\n\n3 directories, 1 file\n")]
    [InlineData("-P s", "d\ns\nb\nt\na\n\n3 directories, 2 files\n")]
    [InlineData("-P empty", "d\n\n0 directories, 0 files\n")]
    [InlineData("-P empty --matchdirs", "d\nempty\n\n2 directories, 0 files\n")]
    [InlineData("-P a -L1", "d\n\n0 directories, 0 files\n")]
    [InlineData("-P s -L1 --matchdirs", "d\ns\n\n2 directories, 0 files\n")]
    [InlineData("-d", "d\nempty\ns\nt\n\n4 directories\n")]
    public async Task PruneCountsOnlySurvivingBranches(string flags, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/d/s/t/a", "a");
        host.AddFile("/d/s/b", "b");
        host.AddDirectory("/d/empty");
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(
            BuildInvocation("tree", ["-i", "--prune", "--prune", .. flags.Split(' '), "d"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-o=out")]
    [InlineData("-oout")]
    [InlineData("-io=out")]
    [InlineData("-Ib")]
    [InlineData("-I=a")]
    [InlineData("-P*.txt")]
    [InlineData("-L=1")]
    public async Task InvalidGroupCannotPublishAReport(string option)
    {
        var host = new MockFileSystem
        {
            BeforeWritableOpen = _ => throw new InvalidOperationException("Unexpected file creation")
        };
        host.AddFile("/out", "keep");
        host.AddDirectory("/d");
        var tool = Assert.IsType<Error>(ShellTreeTool.TryParse(BuildInvocation("tree", "--noreport", option, "d")));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.NotEmpty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.PathInfoBatches);
        Assert.Equal("keep", host.ReadFile("/out"));
    }

    [Theory]
    [InlineData("-oi out -P a -L1")]
    [InlineData("-oP out a -L1i")]
    [InlineData("-Li 1 -Po a out")]
    [InlineData("-L1 -iIo b out")]
    [InlineData("-iIPo b a out -L1")]
    public async Task GroupedOptionsConsumeSeparateWordsInOrder(string flags)
    {
        var host = new MockFileSystem();
        host.AddFile("/d/a", "a");
        host.AddFile("/d/b", "b");
        host.AddFile("/d/z/a", "sub");
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(
            BuildInvocation("tree", ["--noreport", ..flags.Split(' '), "d"])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("d\na\nz\n", host.ReadFile("/out"));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task NamedReportDoesNotDiscoverItselfOrOverwriteEarlierOption()
    {
        var budget = new MemoryGovernor(TestMemoryBudget.DefaultBytes);
        var host = new MockFileSystem { MemoryBudget = budget };
        host.AddFile("/keep", "sentinel");
        host.AddDirectory("/d/z");
        host.AddFile("/d/a/x", "");
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(
            BuildInvocation("tree", "--prune", "-o", "keep", "-o", "d/result", "d")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("d\n└── a\n    └── x\n\n2 directories, 1 file\n", host.ReadFile("/d/result"));
        Assert.Equal("sentinel", host.ReadFile("/keep"));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public async Task UnaffordableReportLeavesExistingFileInPlace()
    {
        var budget = new MemoryGovernor(65536);
        var host = new MockFileSystem { MemoryBudget = budget };
        host.AddFile("/keep", "sentinel");
        host.AddFile("/d/a", "a");
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(BuildInvocation("tree", "-o", "keep", "d")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("budget", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("sentinel", host.ReadFile("/keep"));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData(true, "tree: report: write failed\n")]
    [InlineData(false, "tree: report: close failed\n")]
    public async Task ReportOwnerClosesOnceAndKeepsFirstFailure(bool writeError, string expected)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        host.EnqueueDirectoryEntries([]);
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueAppendResult(writeError ? DescriptorWriteResult.Failure(new OperationError("write failed\n"))
            : DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueCloseDescriptorResult(new OperationError("close failed\n"));
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(
            BuildInvocation("tree", "-o", "report", "--noreport", "d")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
        Assert.Equal(FileDescriptor.StdErr, host.Appends[^1].Descriptor);
        Assert.Equal(expected, System.Text.Encoding.UTF8.GetString(host.Appends[^1].Content));
    }

    [Theory]
    [InlineData("-v --sort=name", "a002\na02\na10\na2\n")]
    [InlineData("--sort=name -vv", "a002\na02\na2\na10\n")]
    [InlineData("--sort=version -rr", "a10\na2\na02\na002\n")]
    [InlineData("--sort=size", "a2\na002\na10\na02\n")]
    [InlineData("--sort=size -r", "a02\na10\na002\na2\n")]
    public async Task OrderAndReverseKeepSortKeysPairedWithEntries(string flags, string expected)
    {
        foreach (var available in new[] { false, true })
        {
            var host = new MockFileSystem { IncludeListingMetadata = available };
            host.AddFile("/d/a2", "123");
            host.AddFile("/d/a10", "12");
            host.AddFile("/d/a02", "");
            host.AddFile("/d/a002", "12");
            var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(
                BuildInvocation("tree", ["-i", "--noreport", .. flags.Split(' '), "d"])));

            Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
            Assert.Equal("d\n" + expected, host.GetOutput(FileDescriptor.StdOut));
            Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        }
    }

    [Theory]
    [InlineData("s", "d\nd/s\nd/s/nested\nd/s/nested/b\nd/t\n")]
    [InlineData("d", "d\nd/s\nd/s/nested\nd/s/nested/b\nd/t\nd/t/a\n")]
    public async Task MatchingDirectorySelectsDescendantsButPreservesExclusions(string pattern, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/d/s/nested/b", "");
        host.AddFile("/d/s/skip", "");
        host.AddFile("/d/t/a", "");
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(BuildInvocation("tree",
            "-if", "--noreport", "--matchdirs", "--matchdirs", "-P", pattern, "-I", "skip", "d")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Tree_DisappearingListedEntryKeepsZeroSize()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        var root = new FilePathInfo(FilePathKind.Directory,
            new FileMetadata(0, DateTimeOffset.UnixEpoch, FileAccessRights.Read | FileAccessRights.Write | FileAccessRights.Execute, null, null, specialModeBits: null, ownershipMatch: null, identity: null));
        host.EnqueuePathInfo(root);
        host.EnqueueDirectoryEntries([new DirectoryEntry("gone", FilePathKind.File)]);
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.Missing, default));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(BuildInvocation("tree", "-h", "--noreport", "/")));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(2, host.Appends.Count);
        Assert.Equal("[   0]  /\n"u8.ToArray(), host.Appends[0].Content);
        Assert.Equal("└── [   0]  gone\n"u8.ToArray(), host.Appends[1].Content);
        Assert.All(host.Appends, append => Assert.Equal(FileDescriptor.StdOut, append.Descriptor));
    }

    [Theory]
    [InlineData("/\n├── docs\n│\u00a0\u00a0 └── readme.txt\n└── top\n\n2 directories, 2 files\n")]
    [InlineData("/\n├── docs\n└── top\n\n2 directories, 1 file\n", "-L2", "-L", "1")]
    [InlineData("/\n└── docs\n\n2 directories\n", "-d")]
    [InlineData("/\n└── /docs\n    └── /docs/readme.txt\n", "-f", "-P", "*.txt", "--noreport")]
    [InlineData("/\n\n0 directories, 0 files\n", "-I", "docs", "-I", "top")]
    [InlineData("/\ndocs\nreadme.txt\ntop\n", "-in", "-n", "--noreport")]
    [InlineData("/\ndocs\nreadme.txt\ntop\n", "-iCn", "--noreport")]
    [InlineData("/\ntop\n", "-ii", "-I", "*/", "--noreport", "--noreport")]
    public async Task CountsOnlyVisibleEntries(string expected, params string[] options)
    {
        var host = new MockFileSystem();
        host.AddFile("/docs/readme.txt", "readme");
        host.AddFile("/top", "");
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(BuildInvocation("tree", [.. options, "/"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("?", "1\na\n")]
    [InlineData("a\\", "")]
    [InlineData("a|", ".x\n1\na\nab\né\n")]
    [InlineData("[!a]", "a\n")]
    [InlineData("[^1]", "a\n")]
    [InlineData("[[:alpha:]]", "")]
    [InlineData("a[", "a\nab\n")]
    [InlineData("\\a", "a\n")]
    [InlineData("[0-9]|é", "1\né\n")]
    [InlineData(".x", ".x\n")]
    [InlineData("d/a*", "a\nab\n")]
    [InlineData("d/*/a", "")]
    public async Task BytePatternsMatchEntriesWithoutCrossingSeparators(string pattern, string expected)
    {
        var host = new MockFileSystem();
        foreach (var name in new[] { ".x", "1", "a", "ab", "é" })
            host.AddFile("/d/" + name, "");
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(
            BuildInvocation("tree", "-ia", "--noreport", "-P", pattern, "d")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("d\n" + expected, host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-i", "d\né¢a\\205b\n")]
    [InlineData("-iN", "d\né¢a\u0085b\n")]
    public async Task ControlCharactersAreQuotedOnlyForDisplay(string flags, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/d/é¢a\u0085b", "");
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(
            BuildInvocation("tree", flags, "--noreport", "-P", "é¢*", "d")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task MatchesFilePatternsAtAnyDepthAndPrunesExcludedDirectories()
    {
        var host = new MockFileSystem();
        host.AddFile("/d/a/keep", "");
        host.AddFile("/d/a/sub/keep", "");
        host.AddFile("/d/other", "");
        host.AddFile("/d/skip/keep", "");
        host.AddFile("/d/no", "");
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(BuildInvocation("tree",
            "-if", "-P", "a/**/keep", "-P", "other", "-I", "skip/", "-I", "other/", "d/")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("d\nd/a\nd/a/keep\nd/a/sub\nd/a/sub/keep\nd/other\n\n3 directories, 3 files\n",
            host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(3, host.DirectoryListingBatches.Count);
    }

    [Theory]
    [InlineData("-L0")]
    [InlineData("-L-1")]
    [InlineData("-Lbad")]
    public async Task RejectsInvalidLevelEvenBeforeValidRepeat(string level)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsAssignableFrom<IShellTool>(ShellTreeTool.TryParse(BuildInvocation("tree", level, "-L1")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.NotEmpty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.PathInfoBatches);
    }

    [Theory]
    [InlineData("-ih", "[   0]  d\n[1.1K]  file\n")]
    [InlineData("-is", "[          0]  d\n[       1111]  file\n")]
    public async Task FormatsSizesInInvariantUnits(string option, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/d/file", new string('x', 1111));
        var tool = Assert.IsType<ShellTreeTool>(ShellTreeTool.TryParse(BuildInvocation("tree", option, "--noreport", "d")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
    }
}
