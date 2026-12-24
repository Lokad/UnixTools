using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed class FoldTests
{
    [Theory]
    [InlineData("-w1", "漢\n\u0301\n漢\n\u200d\n漢\n\0\n漢\bX\n\t\n\u0301\n")]
    [InlineData("-sw1", "漢\n\u0301\n漢\n\u200d\n漢\n\0\n漢\bX\n\t\n\u0301\n")]
    [InlineData("-w2", "漢\u0301\n漢\u200d\n漢\0\n漢\bX\n\t\n\u0301\n")]
    [InlineData("-cw1", "漢\n\u0301\n漢\n\u200d\n漢\n\0\n漢\bX\n\t\n\u0301\n")]
    public async Task WrapAfterAnOversizeGlyphEvenBeforeZeroWidthInput(string option, string expected)
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = 1 };
        host.SetStandardInput("漢\u0301\n漢\u200d\n漢\0\n漢\bX\n\t\u0301\n");
        var tool = Assert.IsType<Fold>(Fold.TryParse(BuildInvocation("fold", option)));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(Utf8Text.Encode(expected).ToArray(), host.GetOutputBytes(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-w2", "a\0b\na\u00ad\nb\na\u200bb\na\u0001\nb\n")]
    [InlineData("-cw2", "a\0\nb\na\u00ad\nb\na\u200b\nb\na\u0001\nb\n")]
    [InlineData("-bw2", "a\0\nb\na\n\u00ad\nb\na\n\u200b\nb\na\u0001\nb\n")]
    public async Task Fold_SeparatesDisplayWidthsFromCharacterAndByteCounts(string option, string expected)
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = 1 };
        host.SetStandardInput("a\0b\na\u00adb\na\u200bb\na\u0001b\n");
        var tool = Assert.IsType<Fold>(Fold.TryParse(new CommandInvocation("fold",
            [ShellValue.FromText(option)], ShellPath.Root, [], null, null, null)));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(Utf8Text.Encode(expected).ToArray(), host.GetOutputBytes(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(13)]
    public async Task Fold_BlankAndWordMayFallInDifferentReads(int window)
    {
        var budget = new Hosting.Memory.MemoryGovernor(256 * 1024);
        var host = new MockFileSystem { MemoryBudget = budget, MaximumReadWindowBytes = window };
        host.SetStandardInput("ab cdefgh\na\u2003bcd\nab c\bd\nab c");
        var tool = Assert.IsType<Fold>(Fold.TryParse(new CommandInvocation("fold",
            [ShellValue.FromText("-sw4")], ShellPath.Root, [], null, null, null)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("ab \ncdef\ngh\na\u2003\nbcd\nab c\bd\nab c", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData("a\b\t", "a\b\n\t")]
    [InlineData("\b\t", "\b\n\t")]
    [InlineData("a\b\n\t", "a\b\n\t")]
    public async Task Fold_TracksLineContentAcrossReads(string input, string expected)
    {
        var bytes = Utf8Text.Encode(input);
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        for (var index = 0; index < bytes.Length; index++)
        {
            host.EnqueueByteReadResult(bytes.Slice(index, 1),
                ByteReadResult.Success(1, reachedEoF: index == bytes.Length - 1));
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        }
        var tool = Assert.IsType<Fold>(Fold.TryParse(new CommandInvocation("fold", [ShellValue.FromText("-w"), ShellValue.FromText("4")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.All(host.Appends, append => Assert.Equal(FileDescriptor.StdOut, append.Descriptor));
        Assert.Equal(Utf8Text.Encode(expected).ToArray(),
            host.Appends.SelectMany(append => append.Content).ToArray());
    }

    [Theory]
    [InlineData("éx", 1)]
    [InlineData("界x", 1)]
    [InlineData("界x", 2)]
    [InlineData("😀x", 1)]
    [InlineData("😀x", 2)]
    [InlineData("😀x", 3)]
    public async Task Fold_PreservesUtf8AcrossReadBoundaries(string input, int split)
    {
        var bytes = Utf8Text.Encode(input);
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult(bytes[..split], ByteReadResult.Success(split, reachedEoF: false));
        host.EnqueueByteReadResult(bytes[split..], ByteReadResult.Success(bytes.Length - split, reachedEoF: true));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Fold>(Fold.TryParse(new CommandInvocation("fold", [ShellValue.FromText("-w"), ShellValue.FromText("1")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(Utf8Text.Encode(input[..^1] + "\nx").ToArray(), Assert.Single(host.Appends).Content);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Fold_PreservesInvalidAndIncompleteUtf8(bool readFailed)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult(new byte[] { 0xFF, 0xE7 }, ByteReadResult.Success(2, reachedEoF: false));
        host.EnqueueByteReadResult(new byte[] { 0x95 }, readFailed
            ? ByteReadResult.Failure(1, new OperationError("provider failed\n"), reachedEoF: false)
            : ByteReadResult.Success(1, reachedEoF: true));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        if (readFailed)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Fold>(Fold.TryParse(new CommandInvocation("fold", [ShellValue.FromText("-w"), ShellValue.FromText("2")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(readFailed ? 1 : 0, exitCode);
        Assert.Equal(new byte[] { 0xFF, 0xE7, (byte)'\n', 0x95 },
            host.Appends.Where(append => append.Descriptor == FileDescriptor.StdOut)
                .SelectMany(append => append.Content).ToArray());
        Assert.Equal(readFailed ? "fold: -: provider failed\n" : "", Utf8Text.Decode(host.Appends
            .Where(append => append.Descriptor == FileDescriptor.StdErr).SelectMany(append => append.Content).ToArray()));
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public async Task Fold_StopsAfterOutputClosureAndPreservesFailures(bool appendFailed, bool readFailure, bool closeFailure)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult("abcde"u8.ToArray(), readFailure
            ? ByteReadResult.Failure(5, error: new OperationError("provider failed\r \n"), reachedEoF: false)
            : ByteReadResult.Success(5, reachedEoF: false));
        host.EnqueueAppendResult(!appendFailed
            ? DescriptorWriteResult.Closed
            : DescriptorWriteResult.Failure(new OperationError("Write failed\n")));
        if (readFailure)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        if (appendFailed)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        if (closeFailure)
            host.EnqueueCloseDescriptorException(new IOException("close failed"));
        else
            host.EnqueueCloseDescriptor();
        var tool = Assert.IsType<Fold>(Fold.TryParse(
            new CommandInvocation("fold", [ShellValue.FromText("-w"), ShellValue.FromText("4"), ShellValue.FromText("/first"), ShellValue.FromText("/must-not-open")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(appendFailed ? 1 : readFailure ? 1 : 0, exitCode);
        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
        Assert.Equal("abcd\ne"u8.ToArray(), host.Appends[0].Content);
        var errors = Utf8Text.Decode(host.Appends
            .Where(append => append.Descriptor == FileDescriptor.StdErr)
            .SelectMany(append => append.Content).ToArray());
        Assert.Equal((readFailure ? "fold: /first: provider failed\r \n" : "")
            + (appendFailed ? "fold: Write failed\n" : ""), errors);
    }

    [Fact]
    public async Task Fold_PublishesLongLinesBeforeReadingMoreInput()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        var input = new byte[64 * 1024];
        Array.Fill(input, (byte)'x');
        host.EnqueueByteReadResult(input, ByteReadResult.Success(input.Length, reachedEoF: false));
        host.EnqueueAppendResult(DescriptorWriteResult.Closed);
        var tool = Assert.IsType<Fold>(Fold.TryParse(
            new CommandInvocation("fold", [ShellValue.FromText("-w"), ShellValue.FromText("2147483647")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(input, Assert.Single(host.Appends).Content);
    }

    [Fact]
    public async Task Fold_ReportsInputCloseFailure()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueByteReadResult(ReadOnlyMemory<byte>.Empty, ByteReadResult.EndOfFile);
        host.EnqueueCloseDescriptorException(new IOException("close failed"));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Fold>(Fold.TryParse(new CommandInvocation("fold", [ShellValue.FromText("/input")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var failure = await Assert.ThrowsAsync<IOException>(() => tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal("close failed", failure.Message);
        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
    }

    [Fact]
    public async Task Fold_PreservesCancellationAndClosesOwnedInput()
    {
        using var cancellation = new CancellationTokenSource();
        var host = new TestOperationVisitor([]) { BeforeReadBytes = cancellation.Cancel };
        host.EnqueueOpenFileDescriptor(3);
        host.EnqueueCloseDescriptorTask(Task.FromException(new InvalidOperationException("close failed")));
        var tool = Assert.IsType<Fold>(Fold.TryParse(new CommandInvocation("fold", [ShellValue.FromText("/input")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () => await tool.ExecuteAsync(host, cancellation.Token));

        Assert.Equal([new FileDescriptor(3)], host.ClosedDescriptors);
    }
}
