using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class DiffDirectoryTests
{
    private const string Early = "Files d/sub/a and e/sub/a differ\n";
    private const string Nested = "Files d/sub/y.txt and e/sub/y.txt differ\n";
    private const string Direct = "Files d/x.cs and e/x.cs differ\n";

    [Theory]
    [InlineData("-S sub", Early + Nested + Direct)]
    [InlineData("-Ssub --starting-file=sub", Early + Nested + Direct)]
    [InlineData("--starting-file x.cs", Direct)]
    [InlineData("-Sx.cs -S x.cs", Direct)]
    [InlineData("-S z", "")]
    [InlineData("--ignore-file-name-case -S X", Direct)]
    public async Task StartingFileAppliesOnlyAtTopLevel(string options, string expected)
    {
        var host = new MockFileSystem();
        foreach (var name in new[] { "a", "sub/a", "sub/y.txt", "x.cs" })
        {
            host.AddFile("/d/" + name, "left");
            host.AddFile("/e/" + name, "right");
        }
        Assert.Equal(expected.Length == 0 ? 0 : 1, await RunAsync(host, "-rq " + options + " d e"));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-S sub -S x")]
    [InlineData("-Sx --starting-file=X --ignore-file-name-case")]
    [InlineData("--ignore-file-name-case=yes")]
    public async Task InvalidDirectoryOptionsFailBeforeReading(string options)
    {
        var host = new MockFileSystem();
        var tool = UnixToolRegistry.All.Factories["diff"](BuildInvocation("diff", (options + " d e").Split(' ')));
        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.ResolutionBatches);
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.NotEmpty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("--ignore-file-name-case", "Files d/Sub/É and e/sub/é differ\n")]
    [InlineData("--ignore-file-name-case -x é", "")]
    [InlineData("--ignore-file-name-case -X patterns", "")]
    [InlineData("--ignore-file-name-case -i", "")]
    [InlineData("--ignore-file-name-case --no-ignore-file-name-case", "Only in d: Sub\nOnly in e: sub\n")]
    [InlineData("--no-ignore-file-name-case --ignore-file-name-case", "Files d/Sub/É and e/sub/é differ\n")]
    public async Task DirectoryCaseAffectsPairingAndExclusionsIndependentlyOfContent(string flags, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/d/Sub/É", "A");
        host.AddFile("/e/sub/é", "a");
        host.AddFile("/patterns", "é\n");
        Assert.Equal(expected.Length == 0 ? 0 : 1, await RunAsync(host, "-rq " + flags + " d e"));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task FoldedCollisionsPreserveExactPairsAndEveryRemainingEntry()
    {
        var host = new MockFileSystem();
        foreach (var path in new[] { "/d/A", "/d/a", "/e/a", "/d/B", "/e/b", "/e/Z", "/d/AB", "/d/Ab", "/e/aB", "/e/ab" })
            host.AddFile(path, path);
        Assert.Equal(1, await RunAsync(host, "-q --ignore-file-name-case d e"));
        Assert.Equal("Files d/a and e/a differ\nOnly in d: A\nFiles d/AB and e/aB differ\n" +
            "Files d/Ab and e/ab differ\nFiles d/B and e/b differ\nOnly in e: Z\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task OnlyAddedSubtreesCompareAgainstEmptyInOneSidedMode()
    {
        var host = new MockFileSystem();
        host.AddFile("/d/left/a", "old");
        host.AddFile("/e/right/b", "new");
        host.AddFile("/e/right/empty", "");
        Assert.Equal(1, await RunAsync(host, "-rq --unidirectional-new-file d e"));
        Assert.Equal("Only in d: left\nFiles d/right/b and e/right/b differ\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-q d e", "Common subdirectories: d/sub and e/sub\n" + Direct)]
    [InlineData("-rrq d e", Nested + Direct)]
    [InlineData("--recursive -q -x *.cs d e", Nested)]
    [InlineData("-rq --exclude=*.txt d e", Direct)]
    [InlineData("-rq -x*.cs -x*.txt d e", "")]
    [InlineData("-rq -X patterns d e", "")]
    [InlineData("-rq -Xone --exclude-from=- d e", "")]
    [InlineData("-rq -x sub d e", Direct)]
    [InlineData("-rq -x sub/y.txt d e", Nested + Direct)]
    public async Task ComparesByteSortedNamesWithCumulativeBasenameExclusions(string options, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/e/x.cs", "b");
        host.AddFile("/e/sub/y.txt", "a");
        host.AddFile("/d/x.cs", "a");
        host.AddFile("/d/sub/y.txt", "b");
        host.AddFile("/patterns", "*.txt\n*.cs");
        host.AddFile("/one", "*.txt\n");
        host.SetStandardInput("*.cs\n");
        Assert.Equal(expected == "" ? 0 : 1, await RunAsync(host, options));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
        if (options.Contains("-x sub "))
            Assert.Equal(2, host.DirectoryListingBatches.Count);
        if (options.StartsWith("-rrq"))
            Assert.Equal(2, host.ResolutionBatches.Count);
    }

    [Theory]
    [InlineData("-rq", "Only in e: .hidden\nOnly in d: empty\nOnly in d: sub\n")]
    [InlineData("-rqN", "Files d/.hidden and e/.hidden differ\nFiles d/sub/a and e/sub/a differ\n")]
    [InlineData("-rqN -x .*", "Files d/sub/a and e/sub/a differ\n")]
    public async Task ConfirmedMissingSubtreesCanBeComparedAsEmpty(string options, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/d/sub/a", "a\n");
        host.AddFile("/d/empty", "");
        host.AddFile("/e/.hidden", "hidden");
        Assert.Equal(1, await RunAsync(host, options + " d e"));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-rq")]
    [InlineData("-rNq")]
    public async Task IncompleteSideDoesNotProveAbsenceAndKnownDifferencesCannotMaskTrouble(string flags)
    {
        var host = new MockFileSystem
        {
            IncompleteListing = path => path.Path == "/d" ? new OperationError("partial\n") : null
        };
        host.AddFile("/d/x.cs", "x");
        host.AddFile("/e/x.cs", "y");
        host.AddFile("/e/a", "unpaired");
        Assert.Equal(2, await RunAsync(host, flags + " d e"));
        Assert.Equal(Direct, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("diff: d: partial\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-r -x *.xyz d e", "diff -r -x '*.xyz' \"d/two words\" \"e/two words\"\n1c1\n< a\n---\n> b\n")]
    [InlineData("-r -n d e", "diff -r -n \"d/two words\" \"e/two words\"\nd1 1\na1 1\nb\n")]
    [InlineData("-ryW20 --suppress-common-lines d e", "diff -ryW20 --suppress-common-lines \"d/two words\" \"e/two words\"\na     |\tb\n")]
    [InlineData("-rq d e", "Files 'd/two words' and 'e/two words' differ\n")]
    [InlineData("d -r -U 2 -Lold -Lnew e", "diff -r -U 2 -Lold -Lnew old new\n--- old\n+++ new\n@@ -1 +1 @@\n-a\n+b\n")]
    public async Task PreambleIsWrittenOnlyForVisibleTextEdits(string options, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/d/two words", "a\n");
        host.AddFile("/e/two words", "b\n");
        host.AddFile("/d/equal", "ok\n");
        host.AddFile("/e/equal", "ok\n");
        Assert.Equal(1, await RunAsync(host, options));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-r d e/a", "1c1\n< old\n---\n> new\n")]
    [InlineData("-q e/a d", "Files e/a and d/a differ\n")]
    public async Task SingleDirectoryUsesBasename(string options, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/d/a", "old\n");
        host.AddFile("/e/a", "new\n");
        Assert.Equal(1, await RunAsync(host, options));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.DirectoryListingBatches);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-Xmissing d e", "missing")]
    [InlineData("-rDkeep d e", "-D")]
    [InlineData("-r d -", "directory")]
    public async Task InvalidInputsDoNotStartTraversal(string options, string expected)
    {
        var host = new MockFileSystem();
        host.AddDirectory("/d");
        host.AddDirectory("/e");
        Assert.Equal(2, await RunAsync(host, options));
        Assert.Contains(expected, host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.DirectoryListingBatches);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(true, "recursive directory loop")]
    [InlineData(false, "No such file or directory")]
    public async Task FollowedLinkMustResolveToANewBranchEvenWithNewFile(bool loop, string message)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        var directory = new FilePathInfo(FilePathKind.Directory, new FileMetadata(0, DateTimeOffset.UnixEpoch,
            FileAccessRights.Read, null, null, null, null, new FileIdentity(host, 1)));
        host.EnqueuePathInfo(directory);
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        host.EnqueueDirectoryEntries([new DirectoryEntry("sub", FilePathKind.SymbolicLink)]);
        host.EnqueueDirectoryEntries([]);
        host.EnqueuePathInfo(loop ? directory : default);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        Assert.Equal(2, await RunAsync(host, "-rNq d e"));
        var error = Assert.Single(host.Appends);
        Assert.Equal(FileDescriptor.StdErr, error.Descriptor);
        Assert.Equal($"diff: d/sub: {message}\n", System.Text.Encoding.UTF8.GetString(error.Content));
        Assert.Equal(FileLinkFollowing.Follow, host.PathInfoRequests[^1].LinkFollowing);
        Assert.Equal(2, host.DirectoryListingRequests.Count);
    }

    [Fact]
    public async Task ClosedOutputStopsBeforeVisitingTheNextPair()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.Directory));
        host.EnqueueDirectoryEntries([new DirectoryEntry("b", FilePathKind.File), new DirectoryEntry("a", FilePathKind.File)]);
        host.EnqueueDirectoryEntries([new DirectoryEntry("b", FilePathKind.File)]);
        host.EnqueueAppendResult(DescriptorWriteResult.Closed);
        Assert.Equal(1, await RunAsync(host, "-rq d e"));
        Assert.Equal("Only in d: a\n"u8.ToArray(), Assert.Single(host.Appends).Content);
        Assert.Equal(2, host.ResolutionBatches.Count);
    }

    private static Task<int> RunAsync(IShellHost host, string options) =>
        Assert.IsType<Diff>(Diff.TryParse(BuildInvocation("diff", options.Split(' '))))
            .ExecuteAsync(host, CancellationToken.None);
}
