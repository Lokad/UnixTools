using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class DiffMemoryTests
{
    [Theory]
    [InlineData("diff -B", 1413, false)]
    [InlineData("diff -Bu", 1414, false)]
    [InlineData("diff -Bq", 1414, true)]
    [InlineData("diff -B -d", 1414, true)]
    [InlineData("diff -I ^# -H", 1414, false)]
    [InlineData("sdiff -s -I ^#", 1414, true)]
    [InlineData("sdiff -s -B", 1414, false)]
    public async Task IgnoredRowsRemainInvisibleAcrossTheCellLimit(string command, int count, bool reverse)
    {
        var host = new MockFileSystem();
        var rows = Enumerable.Range(0, count).Select(i => $"L{i:D4}\n").ToArray();
        var gap = command.Contains("-I") ? "#x\n" : "\n";
        host.AddFile("/a", string.Concat(rows));
        host.AddFile("/b", gap + string.Join(gap, rows) + gap);
        var tool = CreateTool(command, reverse ? ["b", "a"] : ["a", "b"], FileDescriptor.StdOut, FileDescriptor.StdErr);

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(1000, false)]
    [InlineData(1001, false)]
    [InlineData(1001, true)]
    public async Task LargeIgnoredEndsPreserveAMixedMiddleChange(int blanks, bool changed)
    {
        var host = new MockFileSystem();
        var rows = Enumerable.Range(0, 2500).Select(i => $"L{i:D4}\n").ToArray();
        host.AddFile("/a", string.Concat(rows));
        if (changed)
            rows[1000] = "\nnew\n";
        host.AddFile("/b", new string('\n', 500) + string.Concat(rows) + new string('\n', blanks - 500));
        var tool = CreateTool("diff -B", ["a", "b"], FileDescriptor.StdOut, FileDescriptor.StdErr);

        Assert.Equal(changed ? 1 : 0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(changed ? "1001c1501,1502\n< L1000\n---\n> \n> new\n" : "", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("diff")]
    [InlineData("diff -u")]
    [InlineData("diff -w --strip-trailing-cr")]
    [InlineData("sdiff")]
    public async Task Comparison_BoundsTinyRecordMetadata(string command)
    {
        var host = new MockFileSystem();
        host.AddFile("/left", new string('\n', 1024 * 1024));
        host.AddFile("/right", "");
        var errorDescriptor = new FileDescriptor(42);
        var tool = CreateTool(command, ["/left", "/right"], FileDescriptor.StdOut, errorDescriptor);

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("Shared memory budget exhausted.",
            host.GetOutput(errorDescriptor));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.InRange(host.ReadBytesConsumed, 1, 1024 * 1024 - 1);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("diff")]
    [InlineData("diff -u")]
    [InlineData("sdiff")]
    public async Task Comparison_SharesAllowanceAcrossBothInputs(string command)
    {
        var left = new byte[180_000];
        left.AsSpan().Fill((byte)'\n');
        left[0] = (byte)'x';
        var right = new byte[180_000];
        right.AsSpan().Fill((byte)'\n');

        // Each side fits on its own; together their record/operation overhead does not.
        foreach (var side in new[] { left, right })
        {
            var single = new MockFileSystem();
            single.AddFile("/left", side);
            single.AddFile("/right", "");
            var singleTool = CreateTool(command, ["/left", "/right"], FileDescriptor.DevNull, FileDescriptor.StdErr);
            Assert.Equal(1, await singleTool.ExecuteAsync(single, CancellationToken.None));
            Assert.Empty(single.GetOutput(FileDescriptor.StdErr));
            Assert.Equal(0, single.OpenFileCount);
        }

        var combined = new MockFileSystem();
        combined.AddFile("/left", left);
        combined.AddFile("/right", right);
        var tool = CreateTool(command, ["/left", "/right"], FileDescriptor.DevNull, FileDescriptor.StdErr);
        Assert.Equal(2, await tool.ExecuteAsync(combined, CancellationToken.None));
        Assert.Contains("memory budget", combined.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, combined.OpenFileCount);
    }

    [Theory]
    [InlineData("diff", true)]
    [InlineData("diff -u", true)]
    [InlineData("diff -w", true)]
    [InlineData("sdiff", true)]
    [InlineData("diff", false)]
    [InlineData("diff -u", false)]
    [InlineData("diff -q --strip-trailing-cr", false)]
    [InlineData("sdiff", false)]
    public async Task Comparison_BoundsBuffersAndSplitRecordGrowth(string command, bool terminated)
    {
        var host = new MockFileSystem();
        host.AddFile("/empty", "");
        var chunk = new byte[64 * 1024 + 1];
        chunk.AsSpan().Fill((byte)'x');
        if (terminated)
            chunk[65535] = (byte)'\n';
        var chunkCount = terminated ? 2048 : 512;
        SetGeneratedStandardInput(host, chunk, chunkCount);
        var tool = CreateTool(command, ["-", "/empty"], FileDescriptor.StdOut, FileDescriptor.StdErr);

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("memory budget", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.InRange(host.ReadCallCount, 1, chunkCount);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("diff -b", "180001c180001\n< old\n---\n> new\n")]
    [InlineData("diff -u -Z --strip-trailing-cr -L/left -L/right",
        "--- /left\n+++ /right\n@@ -179998,4 +179998,4 @@\n same \t\n same \t\n same \t\n-old\n+new\n")]
    [InlineData("diff -q -w", "Files /left and /right differ\n")]
    public async Task Diff_StreamsPrefixesEqualUnderComparisonOptions(string command, string expectedOutput)
    {
        // Retaining both prefixes would exceed the record metadata allowance.
        const int prefixCount = 180_000;
        var host = new MockFileSystem();
        host.AddFile("/left", string.Concat(Enumerable.Repeat("same \t\r\n", prefixCount)) + "old\n");
        host.AddFile("/right", string.Concat(Enumerable.Repeat("same\n", prefixCount)) + "new\n");
        var tool = CreateTool(command, ["/left", "/right"], FileDescriptor.StdOut, FileDescriptor.StdErr);

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expectedOutput, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("diff", 0)]
    [InlineData("diff -u", 0)]
    [InlineData("diff -q", 0)]
    [InlineData("diff -U0", 0)]
    [InlineData("diff -U10", 0)]
    [InlineData("diff -U2147483647", 2)]
    [InlineData("sdiff", 0)]
    public async Task Comparison_BoundsRetainedEqualPrefixes(string command, int expectedExitCode)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(4);
        host.EnqueueOpenFileDescriptor(5);
        var chunk = new byte[64 * 1024];
        chunk.AsSpan().Fill((byte)'x');
        chunk[^1] = (byte)'\n';
        // 256 MiB on each side must stream unless the requested context exceeds the budget.
        for (var index = 0; index < 4096; index++)
        {
            host.EnqueueByteReadResult(chunk, ByteReadResult.Success(chunk.Length, reachedEoF: false));
            host.EnqueueByteReadResult(chunk, ByteReadResult.Success(chunk.Length, reachedEoF: false));
        }
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.EndOfFile);
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.EndOfFile);
        for (var index = 0; index < 16; index++)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueCloseDescriptor();
        host.EnqueueCloseDescriptor();
        var tool = CreateTool(command, ["/left", "/right"], FileDescriptor.DevNull, FileDescriptor.StdErr);

        Assert.Equal(expectedExitCode, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal([new FileDescriptor(4), new FileDescriptor(5)], host.ClosedDescriptors);
        if (expectedExitCode == 2)
        {
            var error = Assert.Single(host.Appends);
            Assert.Equal(FileDescriptor.StdErr, error.Descriptor);
            Assert.Equal("Shared memory budget exhausted."u8.ToArray(), error.Content);
        }
        else
        {
            Assert.Empty(host.Appends);
        }
    }

    [Theory]
    [InlineData("diff -u", 8 * 1024 * 1024)]
    [InlineData("diff -u", 17 * 1024 * 512)]
    [InlineData("diff -U1", 17 * 1024 * 512)]
    [InlineData("diff -U0", 17 * 1024 * 512)]
    public async Task Diff_UnifiedStreamsLargeIdenticalRecords(string command, int recordSize)
    {
        var content = new byte[2 * recordSize];
        content.AsSpan().Fill((byte)'x');
        content[recordSize - 1] = (byte)'\n';
        content[^1] = (byte)'\n';
        var host = new MockFileSystem();
        host.AddFile("/left", content);
        host.AddFile("/right", content);
        var tool = CreateTool(command, ["/left", "/right"], FileDescriptor.StdOut, FileDescriptor.StdErr);

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("diff")]
    [InlineData("diff -i")]
    [InlineData("sdiff")]
    public async Task BinaryComparisonReusesProbesAndAvoidsRetainingLines(string command)
    {
        var host = new MockFileSystem();
        var data = new byte[1024 * 1024];
        data.AsSpan().Fill((byte)'\n');
        data[1] = 0;
        host.AddFile("/left", data);
        host.AddFile("/right", "a");
        var tool = CreateTool(command, ["/left", "/right"], FileDescriptor.StdOut, FileDescriptor.StdErr);

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("Binary files /left and /right differ\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(2, host.ReadCallCount);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task CaseFoldingKeepsMalformedBytesDistinct()
    {
        var host = new MockFileSystem();
        host.AddFile("/left", new byte[] { 0xff, (byte)'A', 10 });
        host.AddFile("/right", new byte[] { 0xfe, (byte)'a', 10 });
        var tool = CreateTool("diff -i", ["/left", "/right"], FileDescriptor.StdOut, FileDescriptor.StdErr);

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal<byte>([.. "1c1\n< "u8, 0xff, .. "A\n---\n> "u8, 0xfe, .. "a\n"u8],
            host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Sdiff_SharedStandardInputKeepsStreaming()
    {
        var host = new MockFileSystem();
        var chunk = new byte[64 * 1024 + 1];
        chunk.AsSpan().Fill((byte)'x');
        chunk[65535] = (byte)'\n';
        SetGeneratedStandardInput(host, chunk, 4096);
        var tool = CreateTool("sdiff", ["-", "-"], FileDescriptor.DevNull, FileDescriptor.StdErr);

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(4097, host.ReadCallCount);
    }

    [Theory]
    [InlineData("diff")]
    [InlineData("diff -u")]
    [InlineData("sdiff")]
    public async Task Comparison_CancellationClosesBothInputs(string command)
    {
        using var cancellation = new CancellationTokenSource();
        var host = new MockFileSystem();
        host.AddFile("/left", new string('\n', 128 * 1024));
        host.AddFile("/right", "different\n");
        host.BeforeRead = () =>
        {
            if (host.ReadCallCount == 3)
                cancellation.Cancel();
        };
        var tool = CreateTool(command, ["/left", "/right"], FileDescriptor.DevNull, FileDescriptor.StdErr);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, cancellation.Token));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Sdiff_FlushesEqualPrefixOnMemoryFailure()
    {
        var host = new MockFileSystem();
        host.AddFile("/left", "same\n" + new string('\n', 1024 * 1024));
        host.AddFile("/right", "same\nx\n");
        var tool = CreateTool("sdiff", ["/left", "/right"], FileDescriptor.StdOut, FileDescriptor.StdErr);

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("same" + new string('\t', 8) + "same\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("memory budget", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    private static IShellTool CreateTool(
        string command,
        string[] operands,
        FileDescriptor standardOutput,
        FileDescriptor standardError)
    {
        var words = command.Split(' ');
        var invocation = new CommandInvocation(words[0], [.. words[1..].Select(ShellValue.FromText), .. operands.Select(ShellValue.FromText)], currentDirectory: ShellPath.Root, [],
            stdOut: standardOutput, stdErr: standardError, stdIn: null);
        return words[0] == "diff"
            ? Assert.IsType<Diff>(Diff.TryParse(invocation, Examples.PcreNetUnixRegexEngine.Instance, UnixRegexTextMode.Utf8))
            : Assert.IsType<Sdiff>(Sdiff.TryParse(invocation, Examples.PcreNetUnixRegexEngine.Instance, UnixRegexTextMode.Utf8));
    }

    private static void SetGeneratedStandardInput(MockFileSystem host, byte[] chunk, int chunkCount)
    {
        var descriptor = FileDescriptor.StdIn;
        var readCount = 0;
        host.BeforeDescriptorRead = current => descriptor = current;
        host.BeforeReadBuffer = buffer =>
        {
            if (descriptor != FileDescriptor.StdIn)
                return;
            Assert.Equal(64 * 1024, buffer);
            host.SetStandardInputBytes(readCount++ < chunkCount ? chunk : []);
        };
    }
}
