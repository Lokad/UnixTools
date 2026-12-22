using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class ArchiveOutputTests
{
    [Theory]
    [InlineData("tar")]
    [InlineData("zip")]
    public async Task PartialInputFailureIsNotLostAtTheDeclaredSize(string name)
    {
        var files = new MockFileSystem();
        files.AddFile("/input", "xyz");
        var host = new TestOperationVisitor([]) { FileHost = files };
        host.EnqueueByteReadResult("abc"u8.ToArray(), ByteReadResult.Failure(3, new OperationError("partial read\n"), false));
        files.AfterDescriptorClose = _ => new OperationError("secondary close failure\n");

        Assert.Equal(1, await Create(name, "archive").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal($"{name}: input: partial read\n", files.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(2, host.ClosedDescriptors.Count);
        Assert.Equal(2, host.ClosedDescriptors.Distinct().Count());
        Assert.Equal(0, files.OpenFileCount);
    }

    [Theory]
    [InlineData("tar", false)]
    [InlineData("tar", true)]
    [InlineData("zip", false)]
    [InlineData("zip", true)]
    public async Task FinalizationFailureTakesPrecedenceOverFailedClose(string name, bool cancel)
    {
        using var cancellation = new CancellationTokenSource();
        var files = new MockFileSystem();
        files.AddFile("/input", "payload");
        var host = new TestOperationVisitor([]) { FileHost = files };
        var closed = 0;
        files.AfterDescriptorClose = _ => ++closed == 1 ? null : new OperationError("secondary close failure\n");
        var injected = false;
        host.BeforeAppend = (descriptor, _) =>
        {
            if (injected || closed != 1 || descriptor == FileDescriptor.StdErr)
                return;
            injected = true;
            if (cancel)
                cancellation.Cancel();
            else
                host.EnqueueAppendResult(DescriptorWriteResult.Failure(new OperationError("final write failed\n")));
        };

        var tool = Create(name, "archive");
        if (cancel)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, cancellation.Token));
        else
        {
            Assert.Equal(1, await tool.ExecuteAsync(host, cancellation.Token));
            var outputName = name == "zip" ? "archive.zip" : "archive";
            Assert.Equal($"{name}: {outputName}: final write failed\n", files.GetOutput(FileDescriptor.StdErr));
        }
        Assert.True(injected);
        Assert.Equal(2, closed);
        Assert.Equal(2, host.ClosedDescriptors.Count);
        Assert.Equal(2, host.ClosedDescriptors.Distinct().Count());
        Assert.Equal(0, files.OpenFileCount);
    }

    [Theory]
    [InlineData("tar", true)]
    [InlineData("tar", false)]
    [InlineData("zip", true)]
    [InlineData("zip", false)]
    public async Task FinalizationClosureOnlySucceedsOnBorrowedStdout(string name, bool stdout)
    {
        var files = new MockFileSystem();
        files.AddFile("/input", "payload");
        var host = new TestOperationVisitor([]) { FileHost = files };
        var injected = false;
        host.BeforeAppend = (descriptor, _) =>
        {
            if (!injected && host.ClosedDescriptors.Count == 1 && descriptor != FileDescriptor.StdErr)
            {
                injected = true;
                host.EnqueueAppendResult(DescriptorWriteResult.Closed);
            }
        };
        Assert.Equal(stdout ? 0 : 1, await Create(name, stdout ? "-" : "archive").ExecuteAsync(host, CancellationToken.None));
        Assert.True(injected);
        Assert.Equal(stdout ? 1 : 2, host.ClosedDescriptors.Count);
        Assert.DoesNotContain(FileDescriptor.StdOut, host.ClosedDescriptors);
        Assert.Equal(stdout, files.GetOutput(FileDescriptor.StdErr).Length == 0);
        Assert.Equal(0, files.OpenFileCount);
    }

    private static IShellTool Create(string name, string output) => Assert.IsAssignableFrom<IShellTool>(name == "tar"
        ? Tar.TryParse(BuildInvocation("tar", "-cf", output, "input"))
        : Zip.TryParse(BuildInvocation("zip", output, "input")));
}
