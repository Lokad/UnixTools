using System.Text;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class ColumnTests
{
    [Theory]
    [InlineData("-t -s:", "a   \nl   22\nqq  3\n")]
    [InlineData("-t -s: -L", "a   \n    \nl   22\nqq  3\n")]
    [InlineData("-x", "a\tl:22\tqq:3\n")]
    public async Task NulEndsOnlyTheCurrentRowBeforeWidthsAndSeparators(string flags, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("a\0b:c\n\0xxx:zzz\nl:22\0x\nqq:3\n");
        var tool = Assert.IsType<Column>(Column.TryParse(BuildInvocation("column", flags.Split(' '))));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("Permission denied\n")]
    [InlineData("Permission denied\r\n")]
    [InlineData("Permission denied\n\n")]
    public async Task Column_PreservesHostOpenDiagnostic(string message)
    {
        var host = new MockFileSystem();
        host.AddFile("/input", "x\n");
        host.AddReadOpenError("/input", message);
        var tool = Assert.IsType<Column>(Column.TryParse(
            new CommandInvocation("column", [ShellValue.FromText("/input")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("column: /input: " + message, host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("provider detail\n", false)]
    [InlineData("provider detail\r\n", true)]
    [InlineData("provider detail\n\n", false)]
    public async Task Column_ReturnsFailureAfterInputReadError(string detail, bool reachedEoF)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty,
            ByteReadResult.Failure(0, error: new OperationError(detail), reachedEoF));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Column>(Column.TryParse(new CommandInvocation("column", [], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(1, exitCode);
        var error = Assert.Single(host.Appends);
        Assert.Equal(FileDescriptor.StdErr, error.Descriptor);
        Assert.Equal("column: standard input: " + detail, Encoding.UTF8.GetString(error.Content));
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("61FF620A", "a\\xffb\n")]
    [InlineData("61E2820A", "a\\xe2\\x82\n")]
    [InlineData("FF80C1E282AC0A", "\\xff\\x80\\xc1€\n")]
    [InlineData("6100620A", "a\n")]
    [InlineData("00620A630A", "c\n")]
    public async Task Column_EscapesMalformedBytesAndStopsAtNul(string input, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes(Convert.FromHexString(input));
        var tool = Assert.IsType<Column>(Column.TryParse(BuildInvocation("column", "-t")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-O2,2")]
    [InlineData("-O2,2 -O2,2")]
    [InlineData("-O2,1")]
    public async Task Column_DuplicateOrderIndexesDoNotDiscardData(string flags)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("a=b:c:d\n");
        var tool = Assert.IsType<Column>(Column.TryParse(BuildInvocation("column", ["-t", "-s:", .. flags.Split(' ')])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("c  a=b  d\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Column_PreservesReadExceptionWhenCloseThrows()
    {
        var readException = new InvalidOperationException("primary read failure");
        var host = new TestOperationVisitor([])
        {
            BeforeReadBytes = () => throw readException
        };
        host.EnqueueCloseDescriptorTask(Task.FromException(
            new InvalidOperationException("secondary close failure")));
        host.EnqueueOpenFileDescriptor(3);
        var tool = Assert.IsType<Column>(Column.TryParse(
            new CommandInvocation("column", [ShellValue.FromText("/input")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Same(readException, thrown);
        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
    }

    [Fact]
    public async Task Column_PropagatesDescriptorCloseFailure()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult(
            "value\n"u8.ToArray(),
            ByteReadResult.Success("value\n"u8.Length, reachedEoF: true));
        host.EnqueueCloseDescriptorException(new IOException("close failed"));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Column>(Column.TryParse(
            new CommandInvocation("column", [ShellValue.FromText("/input")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var failure = await Assert.ThrowsAsync<IOException>(() => tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("close failed", failure.Message);
        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("column", true)]
    [InlineData("/usr/bin/column", true)]
    [InlineData("/missing/column", false)]
    [InlineData("not-column", false)]
    public void TryParse_RecognizesOnlySupportedNames(string name, bool supported)
    {
        var tool = Column.TryParse(new CommandInvocation(name, [], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null));

        Assert.Equal(supported, tool is Column);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Column_RendersBytesReturnedWithReadFailure(bool table, bool file)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult("a\nb"u8.ToArray(), ByteReadResult.Failure(3, error: new OperationError("provider detail\r \n"), reachedEoF: table));
        if (file)
        {
            host.EnqueueOpenFileDescriptor(3);
            host.EnqueueCloseDescriptorException(new IOException("secondary close failure"));
        }
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var arguments = new List<string>();
        if (table)
            arguments.Add("-t");
        if (file)
            arguments.Add("./input");
        var tool = Assert.IsType<Column>(Column.TryParse(new CommandInvocation("column",
            arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal<FileDescriptor>(file ? [new(3)] : [], host.ClosedDescriptors);
        Assert.Equal(2, host.Appends.Count);
        Assert.Equal(FileDescriptor.StdErr, host.Appends[0].Descriptor);
        Assert.Equal("column: " + (file ? "./input" : "standard input") + ": provider detail\r \n",
            Encoding.UTF8.GetString(host.Appends[0].Content));
        Assert.Equal(FileDescriptor.StdOut, host.Appends[1].Descriptor);
        Assert.Equal(table ? "a\nb\n" : "a\tb\n", Encoding.UTF8.GetString(host.Appends[1].Content));
    }

    [Fact]
    public async Task Column_DecodesUtf8AcrossShortReadsBeforeReusingStorage()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult(new byte[] { 0xC3 }, ByteReadResult.Success(1, reachedEoF: false));
        host.EnqueueByteReadResult(new byte[] { 0xA9, 10 }, ByteReadResult.Success(2, reachedEoF: false));
        host.EnqueueByteReadResult("x"u8.ToArray(), ByteReadResult.Success(1, reachedEoF: true));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Column>(Column.TryParse(new CommandInvocation("column", [], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("é\tx\n"u8.ToArray(), Assert.Single(host.Appends).Content);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Column_RendersMalformedRowsAndPreservesReadErrors(bool readFailed)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult(new byte[] { (byte)'a', 10, 0xFF, 10 },
            readFailed ? ByteReadResult.Failure(4, new OperationError("provider failed\n"), reachedEoF: true)
                : ByteReadResult.Success(4, reachedEoF: true));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Column>(Column.TryParse(new CommandInvocation("column", [], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(readFailed ? 1 : 0, exitCode);
        Assert.Equal(readFailed ? 2 : 1, host.Appends.Count);
        if (readFailed)
            Assert.Equal("column: standard input: provider failed\n"u8.ToArray(), host.Appends[0].Content);
        Assert.Equal("a\t\\xff\n"u8.ToArray(), host.Appends[^1].Content);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(false, 7)]
    [InlineData(true, 0)]
    [InlineData(true, 7)]
    public async Task Column_StopsRenderingAfterOutputClosure(bool table, int failureExitCode)
    {
        var host = new MockFileSystem
        {
            AppendRemainsOpen = false,
            AppendError = failureExitCode == 0 ? null : new OperationError("Write failed\n")
        };
        host.AddFile("/input", new string('x', 70_000) + "\ntail\n");
        string[] arguments = table ? ["-t", "/input"] : ["/input"];
        var tool = Assert.IsType<Column>(Column.TryParse(new CommandInvocation("column", arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(failureExitCode == 0 ? 0 : 1, exitCode);
        Assert.Equal(failureExitCode == 0 ? 1 : 0, host.AppendCallCount);
        Assert.InRange(host.GetOutputBytes(FileDescriptor.StdOut).Length, 0, 64 * 1024);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task ShellOutputBuffer_EncodesScalarBoundariesAndReplacesUnpairedSurrogates()
    {
        var text = new string('a', 65_533) + "😀\uD800";
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        using var output = new ShellOutputBuffer(host, FileDescriptor.StdOut, CancellationToken.None);

        await output.WriteUtf8Async(text.AsMemory());
        await output.FlushAsync();

        Assert.Equal(2, host.Appends.Count);
        Assert.All(host.Appends, append => Assert.InRange(append.Content.Length, 1, 64 * 1024));
        Assert.Equal(Encoding.UTF8.GetBytes(text), host.Appends.SelectMany(append => append.Content).ToArray());
        Assert.True(output.IsOpen);
    }
}
