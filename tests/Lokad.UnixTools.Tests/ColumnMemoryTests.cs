using System.Text;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tests;

public sealed class ColumnMemoryTests
{
    private const string MemoryError = "column: shared memory budget exhausted\n";

    [Fact]
    public async Task EscapedBytesAreAdmittedAtTheirRenderedLength()
    {
        var budget = new MemoryGovernor(512 * 1024);
        var host = new MockFileSystem { MemoryBudget = budget };
        host.AddFile("/input", Enumerable.Repeat((byte)0xff, 48 * 1024).ToArray());
        var tool = Assert.IsType<Column>(Column.TryParse(BuildInvocation("column", "-t", "input")));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(MemoryError, host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Column_BoundsEmptyRowsAtTheAllowanceBoundary(bool table, bool exceedLimit)
    {
        // The allowance includes the output, fixed workspace, a raw reader buffer and 2048 rows.
        const int lastAcceptedRowCount = 2048;
        var budget = new MemoryGovernor(512 * 1024 + 64);
        var host = new MockFileSystem { MemoryBudget = budget };
        host.AddFile("/input", new string('\n', lastAcceptedRowCount + (exceedLimit ? 1 : 0)));
        string[] arguments = table ? ["-tL", "/input"] : ["-L", "/input"];
        var tool = Assert.IsType<Column>(Column.TryParse(new CommandInvocation(
            "column", arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null)));

        Assert.Equal(exceedLimit ? 1 : 0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(exceedLimit ? MemoryError : "", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Column_BoundsDecodedRowsAndPreservesLimitFailureDuringCleanup(bool table)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        var chunk = new byte[64 * 1024];
        chunk.AsSpan().Fill((byte)'x');
        chunk[^1] = (byte)'\n';
        // Small row/field counts: decoded UTF-16 text must exhaust the allowance.
        EnqueueRepeatedReads(host, chunk, 1100);
        host.EnqueueCloseDescriptorTask(table
            ? Task.FromException(new InvalidOperationException("secondary close failure"))
            : Task.CompletedTask);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var errorDescriptor = new FileDescriptor(42);
        string[] arguments = table ? ["-t", "/input", "/unopened"] : ["/input", "/unopened"];
        var tool = Assert.IsType<Column>(Column.TryParse(new CommandInvocation(
            "column", arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdErr: errorDescriptor, stdIn: null, stdOut: null)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
        var error = Assert.Single(host.Appends);
        Assert.Equal(errorDescriptor, error.Descriptor);
        Assert.Equal(MemoryError, Encoding.UTF8.GetString(error.Content));
    }

    [Fact]
    public async Task Column_BoundsUnterminatedRecordGrowth()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        var chunk = new byte[64 * 1024];
        chunk.AsSpan().Fill((byte)'x');
        EnqueueRepeatedReads(host, chunk, 1024);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var readCount = 0;
        host.BeforeReadBytes = () => readCount++;
        var tool = Assert.IsType<Column>(Column.TryParse(new CommandInvocation("column", [], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.InRange(readCount, 1, 512);
        Assert.Empty(host.ClosedDescriptors);
        var error = Assert.Single(host.Appends);
        Assert.Equal(FileDescriptor.StdErr, error.Descriptor);
        Assert.Equal(MemoryError, Encoding.UTF8.GetString(error.Content));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Column_BoundsRetainedFieldArrays(bool explicitSeparator)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        var chunk = new byte[64 * 1024];
        for (var index = 0; index < chunk.Length; index += 2)
        {
            chunk[index] = (byte)'x';
            chunk[index + 1] = explicitSeparator ? (byte)',' : (byte)' ';
        }
        chunk[^1] = (byte)'\n';
        // Repeated rows share column widths but retain separate field arrays.
        // Text and row overhead alone would fit comfortably in the allowance.
        EnqueueRepeatedReads(host, chunk, 300);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        string[] arguments = explicitSeparator ? ["-t", "-s", ","] : ["-t"];
        var tool = Assert.IsType<Column>(Column.TryParse(new CommandInvocation("column", arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.ClosedDescriptors);
        var error = Assert.Single(host.Appends);
        Assert.Equal(FileDescriptor.StdErr, error.Descriptor);
        Assert.Equal(MemoryError, Encoding.UTF8.GetString(error.Content));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Column_BoundsColumnWidthGrowth(bool explicitSeparator)
    {
        const int fieldCount = 2 * 1024 * 1024;
        var input = new byte[explicitSeparator ? fieldCount : 2 * fieldCount];
        if (explicitSeparator)
            input.AsSpan().Fill((byte)',');
        else
        {
            for (var index = 0; index < input.Length; index += 2)
            {
                input[index] = (byte)'x';
                input[index + 1] = (byte)' ';
            }
        }
        input[^1] = (byte)'\n';
        var host = new MockFileSystem();
        host.AddFile("/input", input);
        string[] arguments = explicitSeparator ? ["-t", "-s", ",", "/input"] : ["-t", "/input"];
        var tool = Assert.IsType<Column>(Column.TryParse(new CommandInvocation("column", arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(MemoryError, host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Column_SharesAllowanceAcrossFilesAndStandardInput(bool table)
    {
        // The first two inputs fit together, but adding stdin exceeds the row budget.
        var host = new MockFileSystem { MemoryBudget = new MemoryGovernor(512 * 1024 + 64) };
        host.AddFile("/first", new string('\n', 1000));
        host.AddFile("/second", new string('\n', 800));
        host.SetStandardInput(new string('\n', 300));
        string[] arguments = table
            ? ["-tL", "/first", "/second", "-", "/unopened"]
            : ["-L", "/first", "/second", "-", "/unopened"];
        var tool = Assert.IsType<Column>(Column.TryParse(new CommandInvocation("column", arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(MemoryError, host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Column_MemoryRejectionTakesPrecedenceOverReadFailure()
    {
        var host = new TestOperationVisitor([])
        {
            RecordAppends = true,
            MemoryBudget = new MemoryGovernor(512 * 1024 + 64)
        };
        var first = Encoding.UTF8.GetBytes(new string('\n', 2000));
        host.EnqueueByteReadResult(first, ByteReadResult.Success(first.Length, reachedEoF: false));
        var final = Encoding.UTF8.GetBytes(new string('\n', 100));
        host.EnqueueByteReadResult(final,
            ByteReadResult.Failure(final.Length, new OperationError("provider failed\n"), reachedEoF: true));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Column>(Column.TryParse(new CommandInvocation(
            "column", [ShellValue.FromText("-L")], ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        var diagnostic = Assert.Single(host.Appends);
        Assert.Equal(FileDescriptor.StdErr, diagnostic.Descriptor);
        Assert.Equal(MemoryError, Encoding.UTF8.GetString(diagnostic.Content));
        Assert.Empty(host.ClosedDescriptors);
    }

    [Fact]
    public async Task BlankRowsAndFinishedReadersDoNotAccumulateAcrossOperands()
    {
        var budget = new MemoryGovernor(384 * 1024);
        var host = new MockFileSystem { MemoryBudget = budget };
        host.AddFile("/input", new string('\n', 10_000) + "x\n");
        var paths = Enumerable.Repeat(ShellValue.FromText("/input"), 8);
        var tool = Assert.IsType<Column>(Column.TryParse(new CommandInvocation("column",
            [ShellValue.FromText("-t"), .. paths], ShellPath.Root, [], null, null, null)));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(string.Concat(Enumerable.Repeat("x\n", 8)), host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, budget.ReservedBytes);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Column_CancellationClosesOwnedInput()
    {
        using var cancellation = new CancellationTokenSource();
        var host = new MockFileSystem();
        host.AddFile("/input", new string('\n', 128 * 1024));
        host.BeforeRead = () =>
        {
            if (host.ReadCallCount == 2)
                cancellation.Cancel();
        };
        var tool = Assert.IsType<Column>(Column.TryParse(new CommandInvocation("column", [ShellValue.FromText("-t"), ShellValue.FromText("/input")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, cancellation.Token));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    private static void EnqueueRepeatedReads(TestOperationVisitor host, byte[] chunk, int count)
    {
        for (var index = 0; index < count; index++)
            host.EnqueueByteReadResult(chunk, ByteReadResult.Success(chunk.Length, reachedEoF: index == count - 1));
    }
}
