using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed partial class HeadTests
{
    [Fact]
    public async Task Head_ReducesLineLimitAfterShortBatches()
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = 2 };
        host.SetStandardInput("x\nx\nx\ntail\n");
        var tool = Assert.IsType<Head>(Head.TryParse(BuildInvocation("head", "-n3")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(6, host.ReadBytesConsumed);
        Assert.Equal("x\nx\nx\n", host.GetOutput(FileDescriptor.StdOut));
        var unread = await host.ReadLinesAsync(FileDescriptor.StdIn, 1, CancellationToken.None);
        Assert.Equal("tail\n"u8.ToArray(), unread.Content.ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Head_DirectClosedInputDoesNotNeedAwkDispatch(bool zeroCount)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsType<Head>(Head.TryParse(new CommandInvocation(
            "head", zeroCount ? [ShellValue.FromText("-n0")] : [], ShellPath.Root, [], FileDescriptor.Closed,
            FileDescriptor.StdOut, FileDescriptor.StdErr)));

        Assert.Equal(zeroCount ? 0 : 1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(zeroCount ? "" : "head: error reading 'standard input': Bad file descriptor\n",
            host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(zeroCount ? 0 : 1, host.ReadCallCount);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Head_DirectOperandsPreserveDiagnosticQuoting()
    {
        var host = new MockFileSystem();
        var tool = Assert.IsType<Head>(Head.TryParse(BuildInvocation(
            "head", "miss'$head", "miss\"head", "miss'\"head", "miss'\\head")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("head: cannot open 'miss'\\''$head' for reading: No such file or directory\n" +
            "head: cannot open 'miss\"head' for reading: No such file or directory\n" +
            "head: cannot open 'miss'\\''\"head' for reading: No such file or directory\n" +
            "head: cannot open 'miss'\\''\\head' for reading: No such file or directory\n",
            host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(string.Empty, host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-n1", false)]
    [InlineData("-n1", true)]
    [InlineData("-c1", false)]
    [InlineData("-c1", true)]
    public async Task Head_StopsOnOutputClosureAndClosesOnlyOwnedInput(string option, bool namedInput)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        if (namedInput)
        {
            host.EnqueueOpenFileDescriptor(9);
            host.EnqueueAppendResult(DescriptorWriteResult.Open); // First operand's header.
            host.EnqueueCloseDescriptor();
        }
        host.EnqueueByteReadResult("a\nb\n"u8.ToArray(), ByteReadResult.Success(4, reachedEoF: false));
        host.EnqueueAppendResult(DescriptorWriteResult.Closed);
        var tool = Assert.IsType<Head>(Head.TryParse(
            BuildInvocation("head", namedInput ? [option, "first", "second"] : [option])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(namedInput ? 2 : 1, host.Appends.Count);
        Assert.Equal(option == "-n1" ? "a\n"u8.ToArray() : "a"u8.ToArray(), host.Appends[^1].Content);
        Assert.Equal<FileDescriptor>(namedInput ? [new(9)] : [], host.ClosedDescriptors);
    }

    [Fact]
    public async Task Head_BoundsLineReadsWithoutSplittingCrOrBinaryBytes()
    {
        var host = new MockFileSystem();
        var input = Enumerable.Repeat((byte)0xff, 131_074).ToArray();
        input[65_535] = 0;
        input[65_536] = (byte)'\r';
        input[131_072] = (byte)'\n';
        host.SetStandardInputBytes(input);
        host.BeforeReadBuffer = size => Assert.InRange(size, 1, 65_536);
        var tool = Assert.IsType<Head>(Head.TryParse(BuildInvocation("head", "-n1")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(input[..131_073], host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal(131_073, host.ReadBytesConsumed);
    }
}
