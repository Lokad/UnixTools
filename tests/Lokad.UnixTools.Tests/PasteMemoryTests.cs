using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed class PasteMemoryTests
{
    private const string LimitError = "Shared memory budget exhausted.";

    [Fact]
    public async Task ParallelInputs_ShareTheMemoryBudget()
    {
        var host = new MockFileSystem();
        var line = new byte[8 * 1024 * 1024];
        line.AsSpan().Fill((byte)'x');
        line[^1] = (byte)'\n';
        host.AddFile("/input", line);
        var errorDescriptor = new FileDescriptor(10_000);
        var tool = Assert.IsType<Paste>(Paste.TryParse(new CommandInvocation(
            "paste", Enumerable.Repeat("/input", 128).ToArray().Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdErr: errorDescriptor, stdIn: null, stdOut: null)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(LimitError, host.GetOutput(errorDescriptor));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.InRange(host.ReadCallCount, 1, 512);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task SerialInputs_ReleaseTheAllowanceBetweenLongRecordsAndFiles()
    {
        var host = new MockFileSystem();
        const int lineLength = 8 * 1024 * 1024;
        var content = new byte[2 * lineLength];
        content.AsSpan().Fill((byte)'x');
        content[lineLength - 1] = (byte)'\n';
        content[^1] = (byte)'\n';
        host.AddFile("/input", content);
        var tool = Assert.IsType<Paste>(Paste.TryParse(new CommandInvocation(
            "paste", [ShellValue.FromText("-s"), ShellValue.FromText("/input"), ShellValue.FromText("/input"), ShellValue.FromText("/input"), ShellValue.FromText("/input")], currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LongUnterminatedRecord_FailsDuringGrowthAndFlushesEarlierOutput(bool serial)
    {
        var host = new MockFileSystem();
        // Leave an unread byte so each generated chunk keeps stdin open.
        var chunk = new byte[64 * 1024 + 1];
        chunk.AsSpan().Fill((byte)'x');
        var firstChunk = chunk.ToArray();
        "prefix\n"u8.CopyTo(firstChunk);
        host.BeforeReadBuffer = _ => host.SetStandardInputBytes(
            host.ReadCallCount == 1 ? firstChunk : host.ReadCallCount <= 512 ? chunk : []);
        var tool = Assert.IsType<Paste>(Paste.TryParse(new CommandInvocation(
            "paste", ((string[])(serial ? ["-s"] : [])).Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(LimitError, host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(serial ? "prefix" : "prefix\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.InRange(host.ReadCallCount, 2, 512);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LargeStreams_DoNotAccumulateChargesAcrossRows(bool serial)
    {
        const int chunkCount = 2560; // 160 MiB, generated without retaining input or output.
        var host = new MockFileSystem();
        var chunk = new byte[64 * 1024 + 1];
        chunk.AsSpan().Fill((byte)'x');
        chunk[65535] = (byte)'\n';
        host.BeforeReadBuffer = _ => host.SetStandardInputBytes(
            host.ReadCallCount <= chunkCount ? chunk : []);
        var tool = Assert.IsType<Paste>(Paste.TryParse(new CommandInvocation(
            "paste", ((string[])(serial ? ["-s", "-", "-"] : ["-", "-"])).Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(chunkCount + 1, host.ReadCallCount);
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 0)]
    public async Task ReaderBudgets_AreBoundedInParallelAndReleasedInSerial(bool serial, int expectedStatus)
    {
        var host = new MockFileSystem();
        host.AddFile("/input", "x\n");
        var operands = Enumerable.Repeat("/input", 2048).ToArray();
        var tool = Assert.IsType<Paste>(Paste.TryParse(new CommandInvocation(
            "paste", serial ? [ShellValue.FromText("-s"), .. operands.Select(ShellValue.FromText)] : operands.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null)));

        Assert.Equal(expectedStatus, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(serial ? "" : LimitError, host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(serial ? operands.Length : 0, host.ReadCallCount);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RepeatedStandardInput_SharesOneReader(bool serial)
    {
        const int operandCount = 2048;
        var host = new MockFileSystem();
        host.SetStandardInput("a\nb\n");
        var operands = Enumerable.Repeat("-", operandCount).ToArray();
        var tool = Assert.IsType<Paste>(Paste.TryParse(new CommandInvocation(
            "paste", serial ? [ShellValue.FromText("-s"), .. operands.Select(ShellValue.FromText)] : operands.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(serial ? "a\tb" + new string('\n', operandCount)
            : "a\tb" + new string('\t', operandCount - 2) + "\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(4, host.ReadBytesConsumed);
    }
}
