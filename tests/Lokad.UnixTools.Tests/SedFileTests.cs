using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class SedFileTests
{
    [Theory]
    [InlineData("w out", "a\nb\nc")]
    [InlineData("2w out", "b\n")]
    [InlineData("7w out", "")]
    [InlineData("N;W out", "a\n")]
    [InlineData("N;w out", "a\nb\n")]
    [InlineData("s/b/B/w out", "B\n")]
    [InlineData("s/x/B/w out", "")]
    [InlineData("s/c/C/w out", "C")]
    [InlineData("w out\nW out", "a\na\nb\nb\nc\nc")]
    [InlineData("w out\ns/b/B/w out", "a\nb\nB\nc")]
    public async Task ScriptOutputsOpenOnceBeforeReadingAndPreserveTerminators(string script, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/input", "a\nb\nc");
        host.AddFile("/out", "replace");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", script, "input")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.ReadFile("/out"));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("w résumé;p ")]
    [InlineData("s/a/a/w résumé;p ")]
    public async Task FilenameRunsThroughTheEndOfTheScriptLine(string script)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("a\0");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-zn", script)));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("a\0", host.ReadFile("/résumé;p "));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("w out")]
    [InlineData("W out")]
    [InlineData("s/a/b/w out")]
    public async Task SandboxRejectsFileEffectsBeforeOpeningAnything(string script)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Sed>(Sed.TryParse(BuildInvocation("sed", "-i", "-e", script, "input", "--sandbox")));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("sandbox", System.Text.Encoding.UTF8.GetString(Assert.Single(host.Appends).Content));
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("w input")]
    [InlineData("w ./input.bak")]
    public async Task RejectsTruncatingAnEditOrItsBackup(string script)
    {
        var host = new MockFileSystem();
        host.AddFile("/input", "source");
        host.AddFile("/input.bak", "backup");
        var tool = Assert.IsType<Sed>(Sed.TryParse(BuildInvocation("sed", "-i.bak", script, "input")));
        Assert.Equal(4, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("source", host.ReadFile("/input"));
        Assert.Equal("backup", host.ReadFile("/input.bak"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task RejectedWriteDoesNotInstallTheInPlaceEdit()
    {
        var host = new MockFileSystem { FailOpenFileAppends = true };
        host.AddFile("/input", "source");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-i", "s/s/S/w side", "input")));
        Assert.Equal(4, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("source", host.ReadFile("/input"));
        Assert.False(host.FileExists("/input.sed-tmp"));
        Assert.Contains("side", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(true, "sed: out: write failed\n")]
    [InlineData(false, "sed: out: close failed\n")]
    public async Task AWriteOrCloseFailureRetiresEveryOutputAndPreservesTheFirstError(bool write, string expected)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueOpenFileDescriptor(4);
        host.EnqueueReadResult(ReadResult.Success("a\n"u8.ToArray(), [], true));
        host.EnqueueAppendResult(write ? DescriptorWriteResult.Failure(new OperationError("write failed\n"))
            : DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueCloseDescriptorResult(new OperationError("close failed\n"));
        host.EnqueueCloseDescriptor();
        var tool = Assert.IsType<Sed>(Sed.TryParse(BuildInvocation("sed", "-n", "-e", "w out", "-e", "3w other")));
        Assert.Equal(4, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal([new FileDescriptor(3), new FileDescriptor(4)], host.ClosedDescriptors);
        Assert.Equal(FileDescriptor.StdErr, host.Appends[^1].Descriptor);
        Assert.Equal(expected, System.Text.Encoding.UTF8.GetString(host.Appends[^1].Content));
    }
}
