using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed partial class HeadTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(65539)]
    public async Task Head_ByteLimitBoundsReadsOfNewlineFreeBinaryInput(int count)
    {
        var host = new MockFileSystem();
        var input = new byte[200_000];
        Array.Fill(input, (byte)0xFF);
        input[1] = 0;
        input[2] = (byte)'\r';
        input[3] = 0xC3;
        input[4] = 0xA9;
        host.AddFile("/input", input);
        var requestedBytes = 0;
        host.BeforeReadBuffer = buffer =>
        {
            Assert.InRange(buffer, 1, 64 * 1024);
            requestedBytes += buffer;
            Assert.InRange(requestedBytes, 0, count);
        };
        var tool = Assert.IsType<Head>(Head.TryParse(BuildInvocation("head", "-c", count.ToString(), "/input")));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(input[..count], host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal(count, requestedBytes);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Head_ByteLimitHandlesShortReadsAndEarlyEof(bool finalDataHasEof)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult(new byte[] { 0, 0xFF }, ByteReadResult.Success(2, reachedEoF: false));
        host.EnqueueByteReadResult("\r"u8.ToArray(), ByteReadResult.Success(1, finalDataHasEof));
        if (!finalDataHasEof)
            host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.EndOfFile);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Head>(Head.TryParse(BuildInvocation("head", "-c", "10")));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(new byte[] { 0, 0xFF, (byte)'\r' }, host.Appends.SelectMany(append => append.Content).ToArray());
        Assert.Empty(host.ClosedDescriptors);
    }

    [Fact]
    public async Task Head_ByteLimitPreservesReadFailureAndClosesFile()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueCloseDescriptor();
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty,
            ByteReadResult.Failure(0, OperationError.BadFileDescriptor, reachedEoF: false));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Head>(Head.TryParse(BuildInvocation("head", "-c", "3", "/input")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        var error = Assert.Single(host.Appends);
        Assert.Equal(FileDescriptor.StdErr, error.Descriptor);
        Assert.Equal("head: error reading '/input': Bad file descriptor\n"u8.ToArray(), error.Content);
        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
    }

    [Fact]
    public async Task Head_LimitsLines()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\nb\nc\n");

        var tool = Assert.IsType<Head>(Head.TryParse(BuildInvocation("head", "-n", "2", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("a\nb\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Head_LimitsBytes()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "abcdef\n");

        var tool = Assert.IsType<Head>(Head.TryParse(BuildInvocation("head", "-c", "3", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("abc", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Head_PreservesAnUnterminatedFinalLine()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\nb");

        var tool = Assert.IsType<Head>(Head.TryParse(BuildInvocation("head", "-n", "2", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("a\nb", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Head_LegacyNumericOptionLimitsLines()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\nb\nc\n");

        var tool = Assert.IsType<Head>(Head.TryParse(BuildInvocation("head", "-1", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("a\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    /// <summary>
    /// Builds a command invocation with UTF-8 encoded arguments for tool tests.
    /// </summary>
    private static CommandInvocation BuildInvocation(string command, params string[] arguments)
    {
        var argumentBytes = new List<string>(arguments.Length);
        for (var index = 0; index < arguments.Length; index++)
        {
            argumentBytes.Add(arguments[index]);
        }

        return new CommandInvocation(command, argumentBytes.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
    }

    /// <summary>
    /// Passes through a string value for test inputs.
    /// </summary>
    private static string Utf8(string value) => value;
}
