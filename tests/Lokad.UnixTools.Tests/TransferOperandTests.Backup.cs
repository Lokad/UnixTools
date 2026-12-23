using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed partial class TransferOperandTests
{
    [Fact]
    public async Task ForceWithBackupStillRefusesSameFile()
    {
        var host = new MockFileSystem { BeforeFileTransfer = _ => Assert.Fail("Unexpected file transfer") };
        host.AddFile("/a", "old");
        Assert.Equal(1, await RunAsync(host, "cp", "-bf", "a", "a"));
        Assert.NotEmpty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal("old", host.ReadFile("/a"));
        Assert.False(host.FileExists("/a~"));
    }

    [Theory]
    [InlineData("cp")]
    [InlineData("mv")]
    public async Task SimpleBackupProtectsParentsOfOtherSources(string command)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "new");
        host.AddFile("/out/a", "old");
        host.AddFile("/out/a~!", "before separator");
        host.AddFile("/out/a~/b", "second");
        Assert.Equal(1, await RunAsync(host, command, "--backup=simple", "a", "out/a~!", "out/a~/b", "out"));
        Assert.Contains("backup would overwrite a source", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("old", host.ReadFile("/out/a"));
        Assert.Equal("new", host.ReadFile("/a"));
        Assert.Equal("second", host.ReadFile("/out/b"));
    }

    [Theory]
    [InlineData("-b", "~", true)]
    [InlineData("-b -b", "~", false)]
    [InlineData("--backup=simple", "~", true)]
    [InlineData("--backup=existing", "~", false)]
    [InlineData("-S .prev", ".prev", true)]
    [InlineData("--backup=numbered --backup=simple", "~", true)]
    public async Task DuplicateSourceWithBackupRefusesToReplaceFreshCopy(string flags, string suffix, bool occupied)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "new");
        host.AddDirectory("/d");
        if (occupied)
            host.AddFile("/d/a", "old");
        Assert.Equal(1, await RunAsync(host, "cp", [.. flags.Split(' '), "a", "a", "d"]));
        Assert.Equal("new", host.ReadFile("/a"));
        Assert.Equal("new", host.ReadFile("/d/a"));
        if (occupied)
            Assert.Equal("old", host.ReadFile("/d/a" + suffix));
        else
            Assert.False(host.FileExists("/d/a" + suffix));
        Assert.False(host.FileExists("/d/a.~1~"));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal("cp: will not overwrite just-created 'd/a' with 'a'\n", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("--backup=numbered", true)]
    [InlineData("--backup=none", false)]
    public async Task DuplicateSourceWithoutSimpleBackup(string flag, bool numbered)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "new");
        host.AddFile("/d/a", "old");
        Assert.Equal(0, await RunAsync(host, "cp", flag, "a", "a", "d"));
        Assert.Equal("new", host.ReadFile("/d/a"));
        Assert.False(host.FileExists("/d/a~"));
        if (numbered)
        {
            Assert.Equal("old", host.ReadFile("/d/a.~1~"));
            Assert.Equal("new", host.ReadFile("/d/a.~2~"));
            Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        }
        else
        {
            Assert.False(host.FileExists("/d/a.~1~"));
            Assert.Contains("specified more than once", host.GetOutput(FileDescriptor.StdErr));
        }
    }

    [Theory]
    [InlineData("cp", "--backup=ex", "~")]
    [InlineData("mv", "--backup=ex --backup=ex", "~")]
    [InlineData("cp", "--backup=ex --backup=nu", ".~1~")]
    [InlineData("mv", "--backup=nu --backup=ex", "~")]
    [InlineData("cp", "--backup=nu --backup=ex --backup=nu", ".~1~")]
    [InlineData("mv", "--backup=nu", ".~1~")]
    [InlineData("cp", "-S.x -S.y", ".y")]
    [InlineData("mv", "--suffix=old -S .new", ".new")]
    [InlineData("cp", "-bS=literal", "=literal")]
    [InlineData("mv", "-b", "~")]
    [InlineData("cp", "--backup=numbered --backup=simple", "~")]
    [InlineData("mv", "--backup=wrong --backup=never --backup", "~")]
    [InlineData("cp", "--backup=numbered -b", ".~1~")]
    [InlineData("mv", "--backup=t -S.extra", ".~1~")]
    [InlineData("cp", "--backup=existing", "~")]
    public async Task BackupControlAndSuffixAreIndependent(string command, string flags, string suffix)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "new");
        host.AddFile("/d/a", "old");
        host.AddFile("/d/a~", "previous");
        Assert.Equal(0, await RunAsync(host, command, [.. flags.Split(' '), "-v", "a", "d"]));
        Assert.Equal("old", host.ReadFile("/d/a" + suffix));
        Assert.Equal("new", host.ReadFile("/d/a"));
        Assert.Equal(command == "cp", host.FileExists("/a"));
        if (suffix != "~")
            Assert.Equal("previous", host.ReadFile("/d/a~"));
        var prefix = command == "cp" ? "" : "renamed ";
        Assert.Equal($"{prefix}'a' -> 'd/a' (backup: 'd/a{suffix}')\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("cp", "--backup=no -b")]
    [InlineData("mv", "--backup=o -S.bak")]
    [InlineData("cp", "--backup=none -b")]
    [InlineData("mv", "--backup=off -S.bak")]
    public async Task ExplicitDisableSuppressesImplicitBackups(string command, string flags)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "new");
        host.AddFile("/out", "old");
        Assert.Equal(0, await RunAsync(host, command, [.. flags.Split(' '), "a", "out"]));
        Assert.Equal("new", host.ReadFile("/out"));
        Assert.False(host.FileExists("/out.bak"));
        Assert.False(host.FileExists("/out~"));
    }

    [Theory]
    [InlineData("cp", "-b -n")]
    [InlineData("cp", "-nbf")]
    [InlineData("mv", "-n -b")]
    [InlineData("mv", "-bn")]
    [InlineData("cp", "-S.x --update=none-fail")]
    [InlineData("mv", "--backup=off --update=none")]
    [InlineData("cp", "--backup=bad")]
    [InlineData("cp", "--backup=n")]
    [InlineData("mv", "--backup=n")]
    [InlineData("cp", "-n --backup=nu")]
    [InlineData("mv", "--backup=ex -n")]
    public async Task InvalidBackupOptionsFailBeforeMutation(string command, string flags)
    {
        var host = new MockFileSystem { BeforeFileTransfer = _ => Assert.Fail("Unexpected file transfer") };
        host.AddFile("/a", "new");
        host.AddFile("/out", "old");
        Assert.Equal(1, await RunAsync(host, command, [.. flags.Split(' '), "a", "out"]));
        Assert.Contains("backup", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("new", host.ReadFile("/a"));
        Assert.Equal("old", host.ReadFile("/out"));
        Assert.False(host.FileExists("/out~"));
        Assert.False(host.FileExists("/out.~1~"));
    }

    [Theory]
    [InlineData("cp", "out")]
    [InlineData("mv", "out")]
    [InlineData("cp", "out~")]
    [InlineData("mv", "./out~")]
    public async Task SimpleBackupCannotClobberTheSource(string command, string source)
    {
        var host = new MockFileSystem { BeforeFileTransfer = _ => Assert.Fail("Unexpected file transfer") };
        host.AddFile("/out", "one");
        host.AddFile("/out~", "two");
        Assert.Equal(1, await RunAsync(host, command, "-b", source, "out"));
        Assert.Equal("one", host.ReadFile("/out"));
        Assert.Equal("two", host.ReadFile("/out~"));
    }

    [Theory]
    [InlineData("cp")]
    [InlineData("mv")]
    public async Task ExistingModeChoosesNextPositiveNumberAndRetriesAConcurrentCreation(string command)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "new");
        host.AddFile("/out", "old");
        host.AddFile("/out.~9~", "version");
        host.AddFile("/out.~099~", "ignored");
        host.AddFile("/out.~90x~", "ignored");
        host.AddFile("/out.~2~", "lower");
        host.BeforeFileTransfer = path =>
        {
            if (path.Path == "/out.~10~")
                host.AddFile(path.Path, "competitor");
        };
        Assert.Equal(0, await RunAsync(host, command, "-b", "a", "out"));
        Assert.Equal("new", host.ReadFile("/out"));
        Assert.Equal("version", host.ReadFile("/out.~9~"));
        Assert.Equal("competitor", host.ReadFile("/out.~10~"));
        Assert.Equal("old", host.ReadFile("/out.~11~"));
        Assert.False(host.FileExists("/out~"));
    }

    [Theory]
    [InlineData("cp")]
    [InlineData("mv")]
    public async Task NumberedBackupsAllowRepeatedDestinations(string command)
    {
        var host = new MockFileSystem();
        host.AddFile("/a/x", "first");
        host.AddFile("/b/x", "second");
        host.AddDirectory("/out");
        Assert.Equal(0, await RunAsync(host, command, "--backup=numbered", "a/x", "b/x", "out"));
        Assert.Equal("first", host.ReadFile("/out/x.~1~"));
        Assert.Equal("second", host.ReadFile("/out/x"));
    }

    [Fact]
    public async Task RecursiveBackupLeavesSkippedFilesAlone()
    {
        var host = new MockFileSystem();
        var earlier = DateTimeOffset.UnixEpoch;
        var later = earlier.AddDays(1);
        host.AddFile("/src/a", "new", later);
        host.AddFile("/src/b", "stale", earlier);
        host.AddFile("/dest/src/a", "old", earlier);
        host.AddFile("/dest/src/b", "keep", later);
        Assert.Equal(0, await RunAsync(host, "cp", "-rbu", "src", "dest"));
        Assert.Equal("new", host.ReadFile("/dest/src/a"));
        Assert.Equal("old", host.ReadFile("/dest/src/a~"));
        Assert.Equal("keep", host.ReadFile("/dest/src/b"));
        Assert.False(host.FileExists("/dest/src/b~"));
    }

    [Theory]
    [InlineData("cp", "--backup")]
    [InlineData("mv", "--backup=numbered")]
    public async Task FailedEnumerationPreventsUnsafeVersionSelection(string command, string option)
    {
        var host = new MockFileSystem
        {
            IncompleteListing = _ => new OperationError("incomplete\n"),
            BeforeFileTransfer = _ => Assert.Fail("Unexpected file transfer")
        };
        host.AddFile("/a", "new");
        host.AddFile("/out", "old");
        Assert.Equal(1, await RunAsync(host, command, option, "a", "out"));
        Assert.Contains("incomplete", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("cp")]
    [InlineData("mv")]
    public async Task CompetingDestinationAndSavedOriginalSurviveFailedTransfer(string command)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "source");
        host.AddFile("/out", "old");
        host.BeforeFileTransfer = path =>
        {
            if (path.Path == "/out" && !host.FileExists("/out"))
                host.AddFile("/out", "competitor");
        };
        Assert.Equal(1, await RunAsync(host, command, "-bv", "a", "out"));
        Assert.Equal("source", host.ReadFile("/a"));
        Assert.Equal("old", host.ReadFile("/out~"));
        Assert.Equal("competitor", host.ReadFile("/out"));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Contains("out~", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("/a")]
    [InlineData("/out")]
    public async Task FailedRenameLeavesTheOriginalInPlace(string failingSource)
    {
        var host = new MockFileSystem
        {
            RenameEntryError = (from, _, _) => from.Path == failingSource
                ? new FileTransferError(new OperationError("denied\n"), FileTransferOperand.Source) : null
        };
        host.AddFile("/a", "source");
        host.AddFile("/out", "old");
        Assert.Equal(1, await RunAsync(host, "mv", "-b", "a", "out"));
        Assert.Equal("old", host.ReadFile("/out"));
        Assert.False(host.FileExists("/out~"));
        Assert.Equal("source", host.ReadFile("/a"));
        Assert.Contains("denied", host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task CancelledReplacementRestoresOriginalWithIndependentToken()
    {
        using var cancel = new CancellationTokenSource();
        var host = new MockFileSystem
        {
            RenameEntryError = (from, _, token) =>
            {
                if (from.Path == "/a")
                    cancel.Cancel();
                token.ThrowIfCancellationRequested();
                return null;
            }
        };
        host.AddFile("/a", "source");
        host.AddFile("/out", "old");
        var invocation = new CommandInvocation("mv", [ShellValue.FromText("-b"), ShellValue.FromText("a"),
            ShellValue.FromText("out")], ShellPath.Root, [], null, null, null);
        var command = Assert.IsAssignableFrom<IShellTool>(Mv.TryParse(invocation));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => command.ExecuteAsync(host, cancel.Token));
        Assert.Equal("old", host.ReadFile("/out"));
        Assert.False(host.FileExists("/out~"));
    }
}
