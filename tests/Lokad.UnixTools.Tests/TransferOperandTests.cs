using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class TransferOperandTests
{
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

    private static Task<int> RunAsync(IShellHost host, string name, params string[] arguments)
    {
        var invocation = new CommandInvocation(name, arguments.Select(ShellValue.FromText).ToArray(),
            ShellPath.Root, [], null, null, null);
        var command = name == "cp" ? Cp.TryParse(invocation) : Mv.TryParse(invocation);
        return Assert.IsAssignableFrom<IShellTool>(command).ExecuteAsync(host, CancellationToken.None);
    }
}
