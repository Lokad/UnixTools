using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed class CutMemoryTests
{
    [Theory]
    [InlineData("-c8388608", 'x', "x\n")]
    [InlineData("-f8388609", '\t', "\n")]
    public async Task LongRecords_DoNotAllocateCharacterOrFieldIndexes(string selection, char value, string expected)
    {
        var content = new byte[8 * 1024 * 1024 + 1];
        content.AsSpan().Fill((byte)value);
        content[^1] = (byte)'\n';
        var host = new MockFileSystem();
        host.AddFile("/input", content);
        var tool = Assert.IsType<Cut>(Cut.TryParse(new CommandInvocation("cut", [ShellValue.FromText(selection), ShellValue.FromText("/input")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var before = GC.GetAllocatedBytesForCurrentThread();
        var execution = tool.ExecuteAsync(host, CancellationToken.None);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // All mock operations complete synchronously. Allow record-buffer growth
        // and ample overhead, but not an index entry for each of the 8 MiB positions.
        Assert.True(execution.IsCompleted);
        Assert.Equal(0, await execution);
        Assert.InRange(allocated, 0, 32 * 1024 * 1024);
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-b1")]
    [InlineData("-c1")]
    [InlineData("-f1")]
    public async Task OversizedRecords_ReportTheLimitAndReleaseInputs(string selection)
    {
        var content = new byte[40 * 1024 * 1024];
        content.AsSpan().Fill((byte)'x');
        "p\n"u8.CopyTo(content);
        var host = new MockFileSystem();
        host.AddFile("/input", content);
        var errorDescriptor = new FileDescriptor(42);
        var tool = Assert.IsType<Cut>(Cut.TryParse(new CommandInvocation(
            "cut", [ShellValue.FromText(selection), ShellValue.FromText("/input")], currentDirectory: ShellPath.Root, [], stdErr: errorDescriptor, stdIn: null, stdOut: null)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("p\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("Shared memory budget exhausted.", host.GetOutput(errorDescriptor));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.InRange(host.ReadCallCount, 1, 600);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task LargeStreams_ReuseTheBudgetBetweenSplitRecords()
    {
        const int chunkSize = 64 * 1024;
        const int chunkCount = 2560; // 160 MiB, delivered as 1 MiB records.
        var chunk = new byte[chunkSize + 1];
        chunk.AsSpan().Fill((byte)'x');
        var terminatedChunk = chunk.ToArray();
        terminatedChunk[chunkSize - 1] = (byte)'\n';
        var host = new MockFileSystem();
        host.BeforeReadBuffer = _ => host.SetStandardInputBytes(host.ReadCallCount > chunkCount
            ? []
            : host.ReadCallCount % 16 == 0 ? terminatedChunk : chunk);
        var tool = Assert.IsType<Cut>(Cut.TryParse(new CommandInvocation("cut", [ShellValue.FromText("-c1")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(string.Concat(Enumerable.Repeat("x\n", 160)), host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(chunkCount + 1, host.ReadCallCount);
    }

    [Fact]
    public async Task ExpandedDelimiters_StreamBeyondTheOldOutputBuilderLimit()
    {
        var host = new MockFileSystem();
        host.AddFile("/input", new string('\t', 256) + "\n");
        var tool = Assert.IsType<Cut>(Cut.TryParse(new CommandInvocation(
            "cut", [ShellValue.FromText("-f1-"), ShellValue.FromText("--output-delimiter=" + new string(':', 512 * 1024)), ShellValue.FromText("/input")], currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(257, host.AppendCallCount); // 128 MiB of separators, then the newline.
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClosedOutput_StopsExpansionAndSkipsLaterInputs(bool appendFailed)
    {
        var host = new MockFileSystem
        {
            AppendRemainsOpen = false,
            AppendError = !appendFailed ? null : new OperationError("Write failed\n")
        };
        host.AddFile("/input", new string('\t', 256) + "\n");
        var tool = Assert.IsType<Cut>(Cut.TryParse(new CommandInvocation(
            "cut", [ShellValue.FromText("-f1-"), ShellValue.FromText("--output-delimiter=" + new string(':', 64 * 1024)), ShellValue.FromText("/input"), ShellValue.FromText("/missing")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(appendFailed ? 1 : 0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(1, host.ReadCallCount);
        Assert.InRange(host.AppendCallCount, 0, 1);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Cancellation_ClosesTheOwnedInput()
    {
        using var cancellation = new CancellationTokenSource();
        var host = new MockFileSystem { BeforeRead = cancellation.Cancel };
        host.AddFile("/input", "x\n");
        var tool = Assert.IsType<Cut>(Cut.TryParse(new CommandInvocation("cut", [ShellValue.FromText("-c1"), ShellValue.FromText("/input")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, cancellation.Token));
        Assert.Equal(0, host.OpenFileCount);
    }
}
