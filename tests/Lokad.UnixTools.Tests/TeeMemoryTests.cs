using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed class TeeMemoryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FanOutReportsLimitAndClosesAllOutputs(bool append)
    {
        var content = new byte[1024 * 1024];
        Array.Fill(content, (byte)'x');
        // Keep append outputs below the spill threshold until their new buffers exhaust the budget.
        // Existing input bytes are shared and do not consume the output allowance.
        var prefix = content[..(256 * 1024)];
        var source = append
            ? TreeSource.Source(Enumerable.Range(1, 200).Select(i => TreeSource.File($"out{i}", prefix)).ToArray())
            : TreeSource.Empty();
        const long MemoryBudgetBytes = 128L * 1024 * 1024;
        var host = new BasicShellHost(source, StandardShellTools.Registry, new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(MemoryBudgetBytes));
        host.SetStandardInput(content);

        var result = await host.RunAsync(
            $"tee {(append ? "-a " : "")}/out{{1..200}} >/dev/null", CancellationToken.None);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("tee: shared memory budget exhausted\n", host.StandardError.TextContent);
        var first = await host.FileTree.GetFileContentAsync("/out1", CancellationToken.None);
        Assert.InRange(first.ContentSize, 1, content.Length);
        // Enough simultaneous opens to expose leaked descriptors, without retaining more file metadata
        // after partial outputs have filled most of the memory allowance.
        var destinations = string.Join(' ', Enumerable.Repeat("/dev/null", 240));
        var next = await host.RunAsync($"tee {destinations} </dev/null >/dev/null", CancellationToken.None);
        Assert.True(next.ExitCode == 0, host.StandardError.TextContent);
    }

    [Fact]
    public async Task BlobOutputsCommitOnceWithoutReplayingChunks()
    {
        var content = new byte[2 * 1024 * 1024];
        var store = new TestContentStore(failCommit: false, failDispose: false);
        const long MemoryBudgetBytes = 128L * 1024 * 1024;
        var host = new BasicShellHost(TreeSource.Empty(), StandardShellTools.Registry, store, ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(MemoryBudgetBytes));
        host.SetStandardInput(content);

        var result = await host.RunAsync("tee /first /second >/dev/null", CancellationToken.None);

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(host.StandardError.TextContent);
        Assert.Equal(2, store.Writers.Count);
        Assert.All(store.Writers, writer =>
        {
            Assert.Equal(content.Length, writer.BytesWritten);
            Assert.Equal(1, writer.CommitCount);
            Assert.Equal(1, writer.DisposeCount);
        });
    }
}
