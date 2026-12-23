using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed partial class TarTests
{
    [Theory]
    [InlineData("--backup", "/a~")]
    [InlineData("--backup --backup", "/a~")]
    [InlineData("--suffix=.old --suffix=.bak", "/a.bak")]
    [InlineData("--backup=numbered --backup=simple", "/a~")]
    [InlineData("--backup=numbered --backup", "/a.~1~")]
    [InlineData("--backup=t --backup=none --backup=nu", "/a.~1~")]
    [InlineData("--backup=existing", "/a.~11~")]
    [InlineData("--backup --keep-newer-files", "/a~")]
    public async Task BackupControlIsIndependentOfExistingFilePolicy(string flags, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/t", await TimedArchiveAsync());
        host.AddFile("/a", "old", DateTimeOffset.FromUnixTimeSeconds(20));
        host.AddFile("/a~", "previous");
        if (expected.EndsWith("11~", StringComparison.Ordinal))
            host.AddFile("/a.~10~", "prior");
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", ["-xf", "t", .. flags.Split(' ')])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("new", host.ReadFile("/a"));
        Assert.Equal("old", host.ReadFile(expected));
        if (expected != "/a~")
            Assert.Equal("previous", host.ReadFile("/a~"));
        Assert.False(host.FileExists("/a~.undo"));
        Assert.False(host.FileExists("/a.tar-tmp"));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(".tar-tmp")]
    [InlineData("~")]
    public async Task BackupReservesItsSuffixAndSkipsOccupiedRecoveryNames(string suffix)
    {
        var host = new MockFileSystem();
        host.AddFile("/t", await TimedArchiveAsync());
        host.AddFile("/a", "old");
        host.AddFile("/a" + suffix, "prior");
        host.AddFile("/a" + suffix + ".undo", "occupied");
        var tool = UnixToolRegistry.All.Factories["tar"](BuildInvocation("tar", "-xf", "t", "--backup", "--suffix=" + suffix));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("new", host.ReadFile("/a"));
        Assert.Equal("old", host.ReadFile("/a" + suffix));
        Assert.Equal("occupied", host.ReadFile("/a" + suffix + ".undo"));
        Assert.False(host.FileExists("/a" + suffix + ".undo.1"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task FreeBackupNameIsReservedBeforeStaging()
    {
        var host = new MockFileSystem();
        host.AddFile("/t", await TimedArchiveAsync());
        host.AddFile("/a", "old");
        var tool = UnixToolRegistry.All.Factories["tar"](BuildInvocation("tar", "-xf", "t", "--backup", "--suffix=.tar-tmp"));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("new", host.ReadFile("/a"));
        Assert.Equal("old", host.ReadFile("/a.tar-tmp"));
        Assert.False(host.FileExists("/a.tar-tmp.1"));
    }

    [Theory]
    [InlineData("write")]
    [InlineData("close")]
    [InlineData("displace")]
    [InlineData("backup")]
    [InlineData("publish")]
    [InlineData("cancel")]
    [InlineData("arrival")]
    public async Task BackupFailureLeavesOriginalAndPreviousBackupRecoverable(string fault)
    {
        using var cancel = new CancellationTokenSource();
        var host = new MockFileSystem { FailOpenFileAppends = fault == "write" };
        host.AddFile("/t", await TimedArchiveAsync());
        host.AddFile("/a", "old");
        host.AddFile("/a~", "previous");
        if (fault == "close")
            host.AfterDescriptorClose = _ => new OperationError("close failed\n");
        host.RenameEntryError = (from, _, _) =>
        {
            if (from.Path == "/a.tar-tmp")
            {
                if (fault == "cancel")
                    cancel.Cancel();
                if (fault == "arrival")
                    host.AddFile("/a", "arrival");
            }
            return (fault, from.Path) is ("displace", "/a~") or ("backup", "/a") or ("publish", "/a.tar-tmp")
                ? new FileTransferError(new OperationError("denied\n"), FileTransferOperand.Source) : null;
        };
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", "-xf", "t", "--backup")));
        if (fault == "cancel")
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, cancel.Token));
        else
        {
            Assert.Equal(1, await tool.ExecuteAsync(host, cancel.Token));
            Assert.NotEmpty(host.GetOutputBytes(FileDescriptor.StdErr));
        }
        var arrival = fault == "arrival";
        Assert.Equal(arrival ? "arrival" : "old", host.ReadFile("/a"));
        Assert.Equal(arrival ? "old" : "previous", host.ReadFile("/a~"));
        Assert.Equal(arrival, host.FileExists("/a~.undo"));
        if (arrival)
            Assert.Equal("previous", host.ReadFile("/a~.undo"));
        Assert.False(host.FileExists("/a.tar-tmp"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RecoveryPreservesChangedBackupEntries(bool publish)
    {
        var host = new MockFileSystem { SupplyFileIdentities = true };
        host.AddFile("/t", await TimedArchiveAsync());
        host.AddFile("/a", "old");
        host.AddFile("/a~", "previous");
        host.RenameEntryError = (from, _, _) =>
        {
            if (from.Path != "/a.tar-tmp")
                return null;
            host.AddFile("/a~.undo", "other");
            return publish ? null : new FileTransferError(new OperationError("denied\n"), FileTransferOperand.Source);
        };
        var tool = UnixToolRegistry.All.Factories["tar"](BuildInvocation("tar", "-xf", "t", "--backup"));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(publish ? "new" : "old", host.ReadFile("/a"));
        Assert.Equal("other", host.ReadFile("/a~.undo"));
        Assert.Equal(publish, host.FileExists("/a~"));
        Assert.False(host.FileExists("/a.tar-tmp"));
        Assert.NotEmpty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("a")]
    [InlineData("a~")]
    public async Task BackupNeverReplacesInputArchive(string path)
    {
        var host = new MockFileSystem();
        var original = await TimedArchiveAsync();
        host.AddFile("/a", "kept");
        host.AddFile("/" + path, original);
        var tool = Assert.IsType<Tar>(Tar.TryParse(BuildInvocation("tar", "-xf", path, "--backup")));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(original, host.ReadFileBytes("/" + path));
        if (path == "a~")
            Assert.Equal("kept", host.ReadFile("/a"));
        Assert.False(host.FileExists("/a.tar-tmp"));
        Assert.Equal(0, host.OpenFileCount);
    }
}
