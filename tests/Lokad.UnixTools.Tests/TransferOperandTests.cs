using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed partial class TransferOperandTests
{
    [Theory]
    [InlineData("cp", "-vniT", true)]
    [InlineData("cp", "-vnfiT", true)]
    [InlineData("mv", "-vniT", true)]
    [InlineData("mv", "-vinfT", false)]
    public async Task MixedFlagGroupsRetainTargetAndVerboseOptions(string command, string flags, bool prompt)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "new");
        host.AddFile("/out", "old");
        host.SetStandardInput("y\n");
        Assert.Equal(0, await RunAsync(host, command, flags, "a", "out"));
        Assert.Equal("new", host.ReadFile("/out"));
        Assert.Equal(prompt ? 2 : 0, host.ReadBytesConsumed);
        Assert.NotEmpty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal(prompt, host.GetOutput(FileDescriptor.StdErr).Contains("overwrite"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("mv", "-nLP")]
    [InlineData("mv", "--dereference")]
    [InlineData("cp", "-inZ")]
    [InlineData("rm", "-ivrZ")]
    public async Task MixedInvalidOptionsFailBeforeMutation(string command, string flags)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "source");
        host.AddFile("/out", "target");
        var tool = UnixToolRegistry.All.Factories[command](BuildInvocation(command, flags, "a", "out"));
        Assert.NotEqual(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.NotEmpty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal("source", host.ReadFile("/a"));
        Assert.Equal("target", host.ReadFile("/out"));
        Assert.Equal(0, host.ReadBytesConsumed);
    }

    [Theory]
    [InlineData("cp", "target", "target/a")]
    [InlineData("cp", "-t target", "target/a")]
    [InlineData("mv", "target", "target/a")]
    [InlineData("mv", "existing", "existing")]
    [InlineData("mv", "-T exact", "exact")]
    public async Task StripTrailingSlashesChangesTheExplicitSourceLookupAndDisplay(string name, string args, string path)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "new");
        host.AddFile("/existing", "old");
        host.AddDirectory("/target");
        Assert.Equal(0, await RunAsync(host, name, ["--strip-trailing-slashes", "-v", "a///", .. args.Split(' ')]));
        Assert.Equal("new", host.ReadFile("/" + path));
        Assert.Contains($"'a' -> '{path}'", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("cp", "existing")]
    [InlineData("cp", "new")]
    [InlineData("mv", "new")]
    public async Task ImplicitDirectTransferStillRequiresDirectoryTraversal(string command, string destination)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "source");
        host.AddFile("/existing", "old");
        Assert.Equal(1, await RunAsync(host, command, "--strip-trailing-slashes", "a/", destination));
        Assert.Equal("source", host.ReadFile("/a"));
        Assert.Equal("old", host.ReadFile("/existing"));
        Assert.False(host.FileExists("/new"));
    }

    [Theory]
    [InlineData("cp", false)]
    [InlineData("cp", true)]
    [InlineData("mv", false)]
    [InlineData("mv", true)]
    public async Task EarlierTargetSurvivesConflictAndLaterOperandsStillRun(string name, bool alreadyExisted)
    {
        var transfers = new List<string>();
        var host = new MockFileSystem { BeforeFileTransfer = path => transfers.Add(path.Path) };
        host.AddFile("/a/x", "A");
        host.AddFile("/b/x", "B");
        host.AddFile("/c/y", "C");
        host.AddDirectory("/dest");
        if (alreadyExisted)
            host.AddFile("/dest/x", "old");

        Assert.Equal(1, await RunAsync(host, name, "a/x", "b/x", "c/y", "dest"));
        Assert.Equal(["/dest/x", "/dest/y"], transfers);
        Assert.Equal("A", host.ReadFile("/dest/x"));
        Assert.Equal("B", host.ReadFile("/b/x"));
        Assert.Equal("C", host.ReadFile("/dest/y"));
        Assert.Equal(name == "cp", host.FileExists("/a/x"));
        Assert.Equal(name == "cp", host.FileExists("/c/y"));
        Assert.Equal($"{name}: will not overwrite just-created 'dest/x' with 'b/x'\n",
            host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("cp")]
    [InlineData("mv")]
    public async Task FailedSourcesDoNotReserveTheDestination(string name)
    {
        var host = new MockFileSystem();
        host.AddDirectory("/dest");
        host.AddFile("/b/x", "B");

        Assert.Equal(1, await RunAsync(host, name, "a/x", "b/x", "dest"));
        Assert.Equal("B", host.ReadFile("/dest/x"));
        Assert.Equal($"{name}: a/x: No such file or directory\n", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("cp", "a/x", 0, "specified more than once")]
    [InlineData("cp", "./a/x", 0, "specified more than once")]
    [InlineData("mv", "./a/x", 1, "No such file or directory")]
    public async Task RepeatedSourceIsHandledAfterSourceValidation(string name, string second, int status, string message)
    {
        var transfers = new List<string>();
        var host = new MockFileSystem { BeforeFileTransfer = path => transfers.Add(path.Path) };
        host.AddDirectory("/dest");
        host.AddFile("/a/x", "A");

        Assert.Equal(status, await RunAsync(host, name, "a/x", second, "dest"));
        Assert.Equal("/dest/x", Assert.Single(transfers));
        Assert.Equal("A", host.ReadFile("/dest/x"));
        Assert.Contains(message, host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-n", "a/", "d", 0)]
    [InlineData("--update=none", "a/", "d", 0)]
    [InlineData("-n", "a/", "b", 0)]
    [InlineData("-n", "a/", "b/", 0)]
    [InlineData("-n", "a", "b/", 0)]
    [InlineData("-n", "a/", "empty", 1)]
    [InlineData("-n", "absent/", "b", 1)]
    [InlineData("-n", "missing/a/", "d", 1)]
    [InlineData("-n", "b/a/", "d", 1)]
    [InlineData("--update=none-fail", "a/", "b", 1)]
    public async Task MoveSkipsTrailingSlashChecksOnlyForOccupiedNoClobberTargets(
        string mode, string source, string destination, int status)
    {
        var host = new MockFileSystem { BeforeFileTransfer = _ => Assert.Fail("Unexpected rename") };
        host.AddFile("/a", "source");
        host.AddFile("/d/a", "old");
        host.AddFile("/b", "old");
        host.AddDirectory("/empty");
        Assert.Equal(status, await RunAsync(host, "mv", mode, source, destination));
        Assert.Equal(status == 0, host.GetOutputBytes(FileDescriptor.StdErr).Length == 0);
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal("source", host.ReadFile("/a"));
        Assert.Equal("old", host.ReadFile("/d/a"));
        Assert.Equal("old", host.ReadFile("/b"));
    }

    [Theory]
    [InlineData("cp")]
    [InlineData("mv")]
    public async Task NoClobberChecksTheSourceEvenForAnOccupiedTarget(string name)
    {
        var host = new MockFileSystem();
        host.AddFile("/existing", "untouched");

        Assert.Equal(1, await RunAsync(host, name, "-n", "missing", "existing"));
        Assert.Equal("untouched", host.ReadFile("/existing"));
        Assert.Equal($"{name}: missing: No such file or directory\n", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("cp")]
    [InlineData("mv")]
    public async Task RepeatedNoClobberSkipsConflictsWithoutAnError(string name)
    {
        var host = new MockFileSystem();
        host.AddDirectory("/dest");
        host.AddFile("/a/x", "A");
        host.AddFile("/b/x", "B");

        Assert.Equal(0, await RunAsync(host, name, "-nn", "--no-clobber", "a/x", "b/x", "dest"));
        Assert.Equal("A", host.ReadFile("/dest/x"));
        Assert.Equal("B", host.ReadFile("/b/x"));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task RecursiveCopiesMergeDirectories()
    {
        var host = new MockFileSystem();
        host.AddDirectory("/dest");
        host.AddFile("/a/x/first", "A");
        host.AddFile("/b/x/last", "B");

        Assert.Equal(0, await RunAsync(host, "cp", "-R", "--recursive", "a/x", "b/x", "dest"));
        Assert.Equal("A", host.ReadFile("/dest/x/first"));
        Assert.Equal("B", host.ReadFile("/dest/x/last"));

        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task PreserveParentsKeepsMatchingBasenamesSeparate()
    {
        var host = new MockFileSystem();
        host.AddDirectory("/dest");
        host.AddFile("/a/x", "A");
        host.AddFile("/b/x", "B");

        Assert.Equal(0, await RunAsync(host, "cp", "--parents", "--parents", "a/x", "b/x", "dest"));
        Assert.Equal("A", host.ReadFile("/dest/a/x"));
        Assert.Equal("B", host.ReadFile("/dest/b/x"));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("cp", 0)]
    [InlineData("mv", 0)]
    [InlineData("cp", 65536)]
    [InlineData("mv", 65536)]
    public async Task TargetTrackingIsAdmittedBeforeTheTransferAndReleased(string name, int capacity)
    {
        var governor = new MemoryGovernor(capacity);
        var host = new MockFileSystem { MemoryBudget = governor };
        host.AddDirectory("/dest");
        host.AddFile("/a", "A");
        host.AddFile("/b", "B");

        Assert.Equal(capacity == 0 ? 1 : 0, await RunAsync(host, name, "a", "b", "dest"));
        Assert.Equal(0, governor.ReservedBytes);
        Assert.Equal(capacity > 0, governor.PeakBytes > 0);
        Assert.Equal(capacity > 0, host.FileExists("/dest/a"));
        Assert.Equal(capacity > 0, host.FileExists("/dest/b"));
        if (capacity == 0)
        {
            Assert.Contains("memory budget exhausted", host.GetOutput(FileDescriptor.StdErr));
            Assert.Equal("A", host.ReadFile("/a"));
            Assert.Equal("B", host.ReadFile("/b"));
        }
    }

    [Theory]
    [InlineData("cp", "'keep me' -> 'out/keep me'\n")]
    [InlineData("mv", "renamed 'keep me' -> 'out/keep me'\n")]
    public async Task VerboseOnlyReportsSuccessfulTransfers(string command, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/keep me", "A");
        host.AddFile("/skip", "B");
        host.AddFile("/out/skip", "old");

        Assert.Equal(1, await RunAsync(host, command, "-nvv", "--verbose", "skip", "missing", "keep me", "out"));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("missing", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("A", host.ReadFile("/out/keep me"));
        Assert.Equal("old", host.ReadFile("/out/skip"));
        Assert.Equal("B", host.ReadFile("/skip"));
    }

    [Theory]
    [InlineData("cp", true)]
    [InlineData("cp", false)]
    [InlineData("mv", true)]
    [InlineData("mv", false)]
    public async Task TerminalVerboseOutputStopsBeforeNextSource(string command, bool failed)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "A");
        host.AddFile("/b", "B");
        host.AddDirectory("/out");
        host.BeforeAppend = (descriptor, _, _) =>
        {
            if (descriptor == FileDescriptor.StdOut)
            {
                if (failed)
                    host.AppendError = new OperationError("write failed\n");
                else
                    host.AppendRemainsOpen = false;
            }
        };

        Assert.Equal(failed ? 1 : 0, await RunAsync(host, command, "-v", "a", "b", "out"));
        Assert.Equal("A", host.ReadFile("/out/a"));
        Assert.Equal("B", host.ReadFile("/b"));
        Assert.False(host.FileExists("/out/b"));
        Assert.DoesNotContain(host.PathInfoBatches.SelectMany(batch => batch.Paths), path => path.Path == "/b");
    }

    [Fact]
    public async Task RecursiveVerboseOutputDistinguishesMergedAndCreatedDirectories()
    {
        var host = new MockFileSystem();
        host.AddFile("/src/sub/f", "content");
        host.AddDirectory("/out/src");

        Assert.Equal(0, await RunAsync(host, "cp", "-rv", "src", "out"));
        Assert.Equal("'src/sub' -> 'out/src/sub'\n'src/sub/f' -> 'out/src/sub/f'\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("content", host.ReadFile("/out/src/sub/f"));
    }

    [Theory]
    [InlineData("d//sub/file", "d -> out/d\nd//sub -> out/d//sub\n'd//sub/file' -> 'out/d//sub/file'\n")]
    [InlineData("/d/sub/file", "/d -> out/d\n/d/sub -> out/d/sub\n'/d/sub/file' -> 'out/d/sub/file'\n")]
    public async Task ParentsAnnouncesEachNewPrefix(string path, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/d/sub/file", "content");
        host.AddDirectory("/out");

        Assert.Equal(0, await RunAsync(host, "cp", "--parents", "--verbose", path, "out/"));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("content", host.ReadFile("/out/d/sub/file"));
    }

    private static Task<int> RunAsync(IShellHost host, string name, params string[] arguments)
    {
        var invocation = new CommandInvocation(name, arguments.Select(ShellValue.FromText).ToArray(),
            ShellPath.Root, [], null, null, null);
        var command = name == "cp" ? Cp.TryParse(invocation) : Mv.TryParse(invocation);
        return Assert.IsAssignableFrom<IShellTool>(command).ExecuteAsync(host, CancellationToken.None);
    }
}
