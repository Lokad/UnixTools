using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed partial class TransferOperandTests
{
    [Theory]
    [InlineData("cp", "-nii", true, true)]
    [InlineData("cp", "--interactive --no-clobber", false, false)]
    [InlineData("cp", "-i -f", true, true)]
    [InlineData("cp", "-i -n --interactive", true, true)]
    [InlineData("cp", "-i --update=none", false, false)]
    [InlineData("mv", "-i --force", false, true)]
    [InlineData("mv", "-n -i", true, true)]
    [InlineData("mv", "-in", false, false)]
    [InlineData("mv", "-ifi", true, true)]
    [InlineData("mv", "--update=none --interactive", false, false)]
    public async Task InteractiveOverwriteOrder(string command, string flags, bool prompt, bool replace)
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = 2 };
        host.AddFile("/a", "new");
        host.AddFile("/out", "original");
        host.SetStandardInput("Yes\nn\n");

        Assert.Equal(0, await RunAsync(host, command, [.. flags.Split(' '), "a", "out"]));
        Assert.Equal(prompt ? $"{command}: overwrite 'out'? " : "", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(prompt ? 4 : 0, host.ReadBytesConsumed);
        Assert.Equal(replace ? "new" : "original", host.ReadFile("/out"));
        Assert.Equal(!replace || command == "cp", host.FileExists("/a"));
    }

    [Theory]
    [InlineData("cp", "")]
    [InlineData("cp", " yes\n")]
    [InlineData("mv", "no\nyes\n")]
    [InlineData("mv", "\n")]
    public async Task DeclinePrecedesBackup(string command, string reply)
    {
        var host = new MockFileSystem { BeforeFileTransfer = _ => Assert.Fail("Unexpected transfer") };
        host.SetStandardInput(reply);
        host.AddFile("/a", "new");
        host.AddFile("/out", "old");

        Assert.Equal(1, await RunAsync(host, command, "-ib", "a", "out"));
        Assert.Equal($"{command}: overwrite 'out'? ", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("old", host.ReadFile("/out"));
        Assert.Equal("new", host.ReadFile("/a"));
        Assert.False(host.FileExists("/out~"));
    }

    [Theory]
    [InlineData("cp")]
    [InlineData("mv")]
    public async Task FailedPromptStopsBeforeLaterSources(string command)
    {
        var host = new MockFileSystem { AppendRemainsOpen = false };
        host.SetStandardInput("yes\n");
        host.AddFile("/a", "new");
        host.AddFile("/b", "next");
        host.AddFile("/out/a", "old");

        Assert.Equal(1, await RunAsync(host, command, "-i", "a", "b", "out"));
        Assert.Equal(0, host.ReadCallCount);
        Assert.Equal("old", host.ReadFile("/out/a"));
        Assert.False(host.FileExists("/out/b"));
    }

    [Fact]
    public async Task ConfirmationCannotReplaceALaterArrival()
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "new");
        host.AddFile("/out", "old");
        host.SetStandardInput("y");
        host.BeforeRead = () => host.AddFile("/out", "different file");

        Assert.Equal(1, await RunAsync(host, "cp", "-i", "a", "out"));
        Assert.Contains("changed", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal("different file", host.ReadFile("/out"));
    }

    [Fact]
    public async Task CancelledReplyCannotAuthorizeMove()
    {
        using var cancel = new CancellationTokenSource();
        var host = new MockFileSystem { BeforeRead = cancel.Cancel };
        host.AddFile("/a", "new");
        host.AddFile("/out", "old");
        host.SetStandardInput("y\n");
        var tool = Assert.IsType<Mv>(Mv.TryParse(BuildInvocation("mv", "-i", "a", "out")));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, cancel.Token));
        Assert.Equal("old", host.ReadFile("/out"));
        Assert.Equal("new", host.ReadFile("/a"));
    }
}
