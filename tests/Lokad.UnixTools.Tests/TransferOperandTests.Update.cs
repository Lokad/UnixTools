using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed partial class TransferOperandTests
{
    [Theory]
    [InlineData("cp", "-n", true)]
    [InlineData("cp", "-nn", true)]
    [InlineData("cp", "--update=none", true)]
    [InlineData("cp", "-u", true)]
    [InlineData("mv", "-n", false)]
    [InlineData("mv", "-u", false)]
    public async Task OnlyCopyWarnsAboutAnAlreadySkippedSource(string command, string option, bool warns)
    {
        var host = new MockFileSystem { BeforeFileTransfer = _ => Assert.Fail("Unexpected transfer") };
        host.AddFile("/a", "first", DateTimeOffset.UnixEpoch);
        host.AddFile("/other/a", "second", DateTimeOffset.UnixEpoch);
        host.AddFile("/out/a", "keep", DateTimeOffset.UnixEpoch);

        Assert.Equal(0, await RunAsync(host, command, option, "a", "other/a", "./a", "out"));
        Assert.Equal(warns ? "cp: warning: source file './a' specified more than once\n" : "",
            host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("keep", host.ReadFile("/out/a"));
        Assert.Equal("first", host.ReadFile("/a"));
        Assert.Equal("second", host.ReadFile("/other/a"));
    }

    [Fact]
    public async Task RejectedNoCopyRenameKeepsBothOperands()
    {
        var host = new MockFileSystem
        {
            RenameEntryError = (_, _, _) => new FileTransferError(new OperationError("rename refused\n"), FileTransferOperand.Source)
        };
        host.AddFile("/a", "new");
        host.AddFile("/b", "old");
        Assert.Equal(1, await RunAsync(host, "mv", "--no-copy", "a", "b"));
        Assert.Contains("rename refused", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("new", host.ReadFile("/a"));
        Assert.Equal("old", host.ReadFile("/b"));
        Assert.Equal(0, host.ReadCallCount);
    }

    [Theory]
    [InlineData("mv", "--no-copy", true)]
    [InlineData("mv", "--no-copy --no-copy", true)]
    [InlineData("cp", "-nf", false)]
    [InlineData("mv", "-nf", true)]
    [InlineData("cp", "-fn", false)]
    [InlineData("mv", "-fn", false)]
    [InlineData("cp", "-n --force", false)]
    [InlineData("mv", "-n --force", true)]
    [InlineData("mv", "--force --no-clobber", false)]
    [InlineData("cp", "-ff --force", true)]
    [InlineData("mv", "-ff --force", true)]
    [InlineData("cp", "--update=none -f", false)]
    [InlineData("mv", "--update=none -f", false)]
    [InlineData("mv", "-n --update=all", false)]
    [InlineData("cp", "--update=none-fail -n", false)]
    [InlineData("cp", "--update=none --update=all", true)]
    [InlineData("mv", "--update=none --update=all", true)]
    public async Task OverwriteSwitchesApplyTheCommandsOwnPrecedence(string command, string flags, bool replace)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "new");
        host.AddFile("/b", "old");

        Assert.Equal(0, await RunAsync(host, command, [.. flags.Split(' '), "a", "b"]));
        Assert.Equal(replace ? "new" : "old", host.ReadFile("/b"));
        Assert.Equal(command == "cp" || !replace, host.FileExists("/a"));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("cp", "--update=old", 0, false)]
    [InlineData("mv", "--update=old --update=old", 1, true)]
    [InlineData("mv", "--update=old --update=a", 0, true)]
    [InlineData("cp", "--update=a --update=o", 0, false)]
    [InlineData("cp", "--update=a --update=old --update=a", -1, true)]
    [InlineData("cp", "-u", -1, false)]
    [InlineData("cp", "-uu", 0, false)]
    [InlineData("cp", "--update", 1, true)]
    [InlineData("cp", "--update=all -u", 0, false)]
    [InlineData("cp", "--update=none --update=older", 1, true)]
    [InlineData("cp", "-u --update=all", 0, true)]
    [InlineData("cp", "-nu", 1, false)]
    [InlineData("mv", "-u", -1, false)]
    [InlineData("mv", "--update=older", 0, false)]
    [InlineData("mv", "--update", 1, true)]
    [InlineData("mv", "-u --update=all", 0, true)]
    [InlineData("mv", "-nu", 1, false)]
    [InlineData("mv", "-nuf", 1, true)]
    [InlineData("mv", "-nuf", 0, false)]
    public async Task OlderOnlyUsesStrictTimestampComparison(string command, string flags, int sourceTicks, bool replace)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "new", DateTimeOffset.UnixEpoch.AddTicks(sourceTicks));
        host.AddFile("/b", "old data", DateTimeOffset.UnixEpoch);

        Assert.Equal(0, await RunAsync(host, command, ["-v", .. flags.Split(' '), "a", "b"]));
        Assert.Equal(replace ? "new" : "old data", host.ReadFile("/b"));
        Assert.Equal(command == "cp" || !replace, host.FileExists("/a"));
        Assert.Equal(replace, host.GetOutput(FileDescriptor.StdOut).Length > 0);
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.All(host.PathInfoBatches, batch => Assert.NotEqual(FilePathInfoRequest.MetadataWithExactSize, batch.Request));
        if (command == "cp")
            Assert.Equal(2, host.PathInfoBatches.Count);
    }

    [Theory]
    [InlineData("cp", "--update=bad", "--update=older")]
    [InlineData("mv", "--update=", "-f")]
    [InlineData("cp", "--update=no", "--update=a")]
    [InlineData("mv", "--update=n", "--update=old")]
    [InlineData("cp", "--no-clobber=false", "--update")]
    [InlineData("mv", "--force=false", "-n")]
    public async Task InvalidEarlierPolicyCannotMutate(string command, string invalid, string valid)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "new");
        host.AddFile("/b", "old");

        Assert.Equal(1, await RunAsync(host, command, invalid, valid, "a", "b"));
        Assert.Empty(host.PathInfoBatches);
        Assert.NotEmpty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("old", host.ReadFile("/b"));
        Assert.Equal("new", host.ReadFile("/a"));
    }

    [Theory]
    [InlineData("cp", "--update=none", 0)]
    [InlineData("mv", "--update=none", 0)]
    [InlineData("cp", "--update=none-fail", 1)]
    [InlineData("mv", "--update=none-fail", 1)]
    [InlineData("cp", "-u", 1)]
    [InlineData("mv", "-u", 1)]
    public async Task LateArrivalIsNeverOverwrittenByAnUncomparedUpdate(string command, string option, int status)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "A");
        host.BeforeFileTransfer = path => host.AddFile(path.Path, "late arrival");

        Assert.Equal(status, await RunAsync(host, command, "-v", option, "a", "b"));
        Assert.Equal("A", host.ReadFile("/a"));
        Assert.Equal("late arrival", host.ReadFile("/b"));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(status == 1, host.GetOutput(FileDescriptor.StdErr).Length > 0);
    }

    [Theory]
    [InlineData("cp")]
    [InlineData("mv")]
    public async Task NoneFailRejectsExistingTargetButTransfersIndependentSources(string command)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "A");
        host.AddFile("/b", "B");
        host.AddFile("/out/a", "old");

        Assert.Equal(1, await RunAsync(host, command, "--update=none-fail", "-t", "out", "a", "b"));
        Assert.Equal("A", host.ReadFile("/a"));
        Assert.Equal("old", host.ReadFile("/out/a"));
        Assert.Equal("B", host.ReadFile("/out/b"));
        Assert.Equal($"{command}: not replacing 'out/a'\n", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("cp")]
    [InlineData("mv")]
    public async Task SameFileStillFailsWithUpdate(string command)
    {
        var host = new MockFileSystem();
        host.AddFile("/file", "unchanged");

        Assert.Equal(1, await RunAsync(host, command, "-u", "file", "file"));
        Assert.Contains("same file", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("unchanged", host.ReadFile("/file"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RecursiveUpdatesCompareEachFileAndReuseListingMetadata(bool available)
    {
        var host = new MockFileSystem { IncludeListingMetadata = available };
        host.AddFile("/d/keep", "source", DateTimeOffset.UnixEpoch);
        host.AddFile("/d/sub/replace", "new", DateTimeOffset.UnixEpoch.AddDays(1));
        host.AddFile("/d/add", "added", DateTimeOffset.UnixEpoch);
        host.AddFile("/out/d/keep", "same time", DateTimeOffset.UnixEpoch);
        host.AddFile("/out/d/sub/replace", "old", DateTimeOffset.UnixEpoch);

        Assert.Equal(0, await RunAsync(host, "cp", "-ru", "d", "out"));
        Assert.Equal("same time", host.ReadFile("/out/d/keep"));
        Assert.Equal("new", host.ReadFile("/out/d/sub/replace"));
        Assert.Equal("added", host.ReadFile("/out/d/add"));
        var lookups = host.PathInfoBatches.SelectMany(batch => batch.Paths).ToArray();
        Assert.Equal(available ? 0 : 2, lookups.Count(path => path.Path.StartsWith("/d/", StringComparison.Ordinal)));
        Assert.All(host.DirectoryMetadataRequests, request => Assert.Equal(DirectoryMetadataRequest.Available, request));
    }

    [Fact]
    public async Task ForcedCopyFailureNeverDeletesTheExistingTarget()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueueCopyResult(new FileTransferError(
            new OperationError("denied\n") { Kind = OperationErrorKind.PermissionDenied },
            FileTransferOperand.Destination));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        Assert.Equal(1, await RunAsync(host, "cp", "-vf", "a", "b"));
        Assert.Single(host.CopyRequests);
        Assert.Empty(host.DeleteFileRequests);
        Assert.Equal(FileDescriptor.StdErr, Assert.Single(host.Appends).Descriptor);
    }
}
