using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tree;

namespace Lokad.UnixTools.Tests;

public sealed partial class TailTests
{
    [Theory]
    [InlineData("-n2", "\na\nb\n", "a\nb\n")]
    [InlineData("-n2", "\na\nb", "a\nb")]
    [InlineData("-zn2", "\0a\0\0", "a\0\0")]
    [InlineData("-n3", "\na\nb", null)]
    public async Task NamedFileUsesLastBlockOnlyWhenItContainsTheWholeSuffix(
        string option, string ending, string? suffix)
    {
        var input = new string('x', 150_000) + ending;
        var counters = new HostCounters();
        await using var host = new BasicShellHost(TreeSource.Source(TreeSource.File("input", input)),
            StandardShellTools.Registry, new MemoryStore(), ShellCaptureLimits.Standard,
            new MemoryGovernor(TestMemoryBudget.DefaultBytes)) { Counters = counters };
        var tool = Assert.IsType<Tail>(Tail.TryParse(BuildInvocation("tail", option, "/input")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.StandardError.TextContent);
        Assert.Equal(suffix ?? input, host.StandardOutput.TextContent);
        if (suffix != null)
            Assert.Equal(65_536, counters.OfferedBytes);
    }

    [Fact]
    public async Task Tail_LimitsLines()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\nb\nc\n");

        var tool = Assert.IsType<Tail>(Tail.TryParse(BuildInvocation("tail", "-n", "2", "/file.txt")));
        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));

        Assert.Equal("b\nc\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Tail_PrintsLinesFromStart()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "header\na\nb\nc\n");

        var tool = Assert.IsType<Tail>(Tail.TryParse(BuildInvocation("tail", "-n", "+2", "/file.txt")));
        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));

        Assert.Equal("a\nb\nc\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Tail_LimitsBytes()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "abcdef\n");

        var tool = Assert.IsType<Tail>(Tail.TryParse(BuildInvocation("tail", "-c", "3", "/file.txt")));
        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));

        Assert.Equal("ef\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Tail_PreservesAnUnterminatedFinalLine()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\nb");

        var tool = Assert.IsType<Tail>(Tail.TryParse(BuildInvocation("tail", "-n", "1", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("b", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Tail_PrintsBytesFromStart()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "abcdef\n");

        var tool = Assert.IsType<Tail>(Tail.TryParse(BuildInvocation("tail", "-c", "+3", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("cdef\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Tail_FollowIsRejected()
    {
        var fileSystem = new MockFileSystem();
        var tool = Assert.IsType<Tail>(Tail.TryParse(BuildInvocation("tail", "-f", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Equal("tail: follow mode is not supported\n", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-n", "1", "", "")]
    [InlineData("-n", "1", "a\n\n", "\n")]
    [InlineData("-n", "2", "a\nb\r\n\0c", "b\r\n\0c")]
    [InlineData("-n", "2147483647", "a\nb", "a\nb")]
    [InlineData("-c", "2147483647", "a\nb", "a\nb")]
    [InlineData("-n", "0", "a\nb", "")]
    [InlineData("-c", "0", "a\nb", "")]
    [InlineData("-n", "+0", "a\nb", "a\nb")]
    [InlineData("-c", "+0", "a\nb", "a\nb")]
    [InlineData("-n", "+2", "a\r\n\0b", "\0b")]
    [InlineData("-c", "+3", "a\r\n\0b", "\n\0b")]
    [InlineData("-n", "+2147483647", "a\nb", "")]
    [InlineData("-c", "+2147483647", "a\nb", "")]
    public async Task Tail_PreservesCountAndByteSemantics(string option, string count, string input, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput(input);
        var tool = Assert.IsType<Tail>(Tail.TryParse(BuildInvocation("tail", option, count)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-n", "2", true)]
    [InlineData("-n", "2", false)]
    [InlineData("-c", "65537", true)]
    [InlineData("-c", "65537", false)]
    [InlineData("-n", "+3", true)]
    [InlineData("-n", "+3", false)]
    [InlineData("-c", "+131073", true)]
    [InlineData("-c", "+131073", false)]
    public async Task Tail_PreservesContentAcrossBlockBoundaries(string option, string count, bool finalNewline)
    {
        var prefix = new string('a', 65535) + "\n" + new string('b', 65535) + "\n";
        var suffix = new string('c', 65536) + "\n" + new string('d', 65537) + (finalNewline ? "\n" : "");
        var input = prefix + suffix;
        var expected = option == "-c" && count == "65537" ? input[^65537..] : suffix;
        var host = new MockFileSystem();
        host.SetStandardInput(input);
        var tool = Assert.IsType<Tail>(Tail.TryParse(BuildInvocation("tail", option, count)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-n", "1", false)]
    [InlineData("-n", "9223372036854775807", true)]
    [InlineData("-c", "9223372036854775807", false)]
    public async Task Tail_RejectsExcessiveRetention(string option, string count, bool blankLines)
    {
        // Generate over 256 MiB without retaining the input in the test host.
        var chunk = new byte[64 * 1024 + 1];
        chunk.AsSpan().Fill(blankLines ? (byte)'\n' : (byte)'x');
        var host = new MockFileSystem();
        host.BeforeReadBuffer = buffer =>
        {
            Assert.InRange(buffer, 1, 64 * 1024);
            Assert.InRange(host.ReadCallCount, 1, 4097);
            host.SetStandardInputBytes(chunk);
        };
        var errorDescriptor = new FileDescriptor(42);
        var invocation = new CommandInvocation("tail", [ShellValue.FromText(option), ShellValue.FromText(count)], currentDirectory: ShellPath.Root, [], stdErr: errorDescriptor, stdIn: null, stdOut: null);
        var tool = Assert.IsType<Tail>(Tail.TryParse(invocation));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("tail: shared memory budget exhausted\n", host.GetOutput(errorDescriptor));
        Assert.Equal(string.Empty, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-n", "1", true, "end", 4096)]
    [InlineData("-c", "3", false, "end", 4096)]
    [InlineData("-n", "+2", false, "end", 4096)]
    [InlineData("-c", "+2147483649", false, "\nend", 32768)]
    public async Task Tail_StreamsInputLargerThanTheRetentionLimit(
        string option, string count, bool terminateChunks, string expected, int chunkCount)
    {
        var chunk = new byte[64 * 1024 + 1];
        chunk.AsSpan().Fill((byte)'x');
        if (terminateChunks)
            chunk[65535] = (byte)'\n';
        var host = new MockFileSystem();
        host.BeforeReadBuffer = buffer =>
        {
            Assert.InRange(buffer, 1, 64 * 1024);
            host.SetStandardInputBytes(host.ReadCallCount <= chunkCount ? chunk : "\nend"u8.ToArray());
        };
        var tool = Assert.IsType<Tail>(Tail.TryParse(BuildInvocation("tail", option, count)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(chunkCount + 1, host.ReadCallCount);
    }

    [Theory]
    [InlineData("-n", "2147483647")]
    [InlineData("-n", "1")]
    [InlineData("-c", "1")]
    public async Task Tail_PreservesTheRequestedSuffixAcrossShortReads(string option, string count)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        var content = "\n"u8.ToArray();
        for (var index = 0; index < 10_000; index++)
            host.EnqueueByteReadResult(content, ByteReadResult.Success(1, reachedEoF: index == 9_999));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Tail>(Tail.TryParse(BuildInvocation("tail", option, count)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        var output = Assert.Single(host.Appends);
        Assert.Equal(FileDescriptor.StdOut, output.Descriptor);
        Assert.Equal(new string('\n', count == "1" ? 1 : 10_000), System.Text.Encoding.UTF8.GetString(output.Content));
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("-n", "1")]
    [InlineData("-c", "1")]
    [InlineData("-n", "+1")]
    [InlineData("-c", "+1")]
    public async Task Tail_ReportsReadFailureAndClosesInput(string option, string count)
    {
        var host = new TestOperationVisitor([]);
        host.EnqueueOpenFileDescriptor(42);
        host.EnqueueByteReadResult("a\nb"u8.ToArray(), ByteReadResult.Failure(3, error: new OperationError("read error\n"), reachedEoF: false));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueCloseDescriptor();
        var tool = Assert.IsType<Tail>(Tail.TryParse(BuildInvocation("tail", option, count, "/input")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal([new FileDescriptor(42)], host.ClosedDescriptors);
    }

    [Fact]
    public async Task Tail_ClosesInputOnCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var host = new MockFileSystem { BeforeRead = cancellation.Cancel };
        host.AddFile("/input", "a\nb");
        var tool = Assert.IsType<Tail>(Tail.TryParse(BuildInvocation("tail", "/input")));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, cancellation.Token));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Tail_StopsWhenOutputCloses(bool appendFailed)
    {
        var host = new MockFileSystem { AppendRemainsOpen = false, AppendError = !appendFailed ? null : new OperationError("Write failed\n") };
        host.AddFile("/input", new byte[256 * 1024]);
        var tool = Assert.IsType<Tail>(Tail.TryParse(BuildInvocation("tail", "-c", "+1", "/input")));

        Assert.Equal(appendFailed ? 1 : 0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(1, host.ReadCallCount);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Tail_HandlesMultipleFilesIndependently()
    {
        var host = new MockFileSystem();
        host.AddFile("/first", "a\nb");
        host.AddFile("/last", "c\nd\n");
        var tool = Assert.IsType<Tail>(Tail.TryParse(BuildInvocation("tail", "-n", "1", "/first", "/missing", "/last")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("==> /first <==\nb\n==> /last <==\nd\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("tail: /missing: No such file or directory\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }
}
