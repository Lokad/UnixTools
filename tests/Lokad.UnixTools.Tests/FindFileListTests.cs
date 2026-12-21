using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tests.EndToEnd;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class FindFileListTests
{
    [Theory]
    [InlineData("-files0-from -", "a b\0-dash\0-\0a b")]
    [InlineData("-files0-from missing -files0-from list", "unused")]
    public async Task StartingPointsAreLiteralAndUseTheLastSource(string options, string stdin)
    {
        var tree = EndToEndHarness.BuildTree([
            ("/a b", ""), ("/-dash", ""), ("/-", ""), ("/list", "a b\0-dash\0-\0a b\0")
        ]);
        await using var result = await EndToEndHarness.RunScriptAsync($"find {options} -print0", tree,
            System.Text.Encoding.UTF8.GetBytes(stdin));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("a b\0-dash\0-\0a b\0", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task InvalidNamesAreDiagnosedAndSkippedWhileLaterValidNamesAreVisited()
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "a");
        host.AddFile("/b", "b");
        host.SetStandardInputBytes([.. "a\0\0bad\nname\0"u8, 255, 0, .. "missing\0b"u8]);
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "-files0-from", "-")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("a\nb\n", host.GetOutput(FileDescriptor.StdOut));
        var error = host.GetOutput(FileDescriptor.StdErr);
        Assert.Contains(":2: invalid zero-length file name", error);
        Assert.Contains(":3: invalid path", error);
        Assert.Contains(":4: invalid UTF-8", error);
        Assert.Contains("missing", error);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task EmptyListDoesNotFallBackToCurrentDirectory()
    {
        var host = new MockFileSystem();
        host.SetStandardInput("");
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "-files0-from", "-", "-delete")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.PathInfoBatches);
        Assert.Empty(host.DirectoryListingBatches);
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task MixedStartingPointsFailBeforeOpeningOrDeletingAnything()
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "");
        var tool = Assert.IsType<Error>(Find.TryParse(BuildInvocation("find", "a", "-files0-from", "names", "-delete")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.ResolutionBatches);
        Assert.Empty(host.PathInfoBatches);
        Assert.Contains("-files0-from", host.GetOutput(FileDescriptor.StdErr));
        Assert.True(host.FileExists("/a"));
    }

    [Fact]
    public async Task QuitLeavesTheNextStandardInputRecordAvailable()
    {
        var host = new MockFileSystem();
        host.SetStandardInput("a\0b\0");
        host.AddFile("/a", "");
        host.AddFile("/b", "");
        var first = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "-files0-from", "-", "-print", "-quit")));
        var second = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "-files0-from", "-")));

        Assert.Equal(0, await first.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("a\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, await second.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("a\nb\n", host.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task FailedListReadCannotTurnAPartialNameIntoADeletion()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult("a\0b"u8.ToArray(), ByteReadResult.Failure(3, new OperationError("read failed\n"), true));
        host.EnqueuePathInfo(FilePathInfo.FromKind(FilePathKind.File));
        host.EnqueueDeleteFileResult(null);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "-files0-from", "-", "-delete")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("/a", Assert.Single(host.DeleteFileRequests).Path);
        Assert.Empty(host.ClosedDescriptors);
        Assert.Equal(FileDescriptor.StdErr, Assert.Single(host.Appends).Descriptor);
    }

    [Fact]
    public async Task FailedListCloseRetainsCompletedOutput()
    {
        var host = new MockFileSystem { AfterDescriptorClose = _ => new OperationError("close failed\n") };
        host.AddFile("/a", "");
        host.AddFile("/names", "a\0");
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation("find", "-files0-from", "names")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("a\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("close failed", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }
}
