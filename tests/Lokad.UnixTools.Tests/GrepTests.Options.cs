using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public partial class GrepTests
{
    [Theory]
    [InlineData("-dbad", 1)]
    [InlineData("-dinvalid -dskip", 1)]
    [InlineData("-dbad -r", 1)]
    [InlineData("-r --directories=bad", 1)]
    [InlineData("-dre", 1)]
    [InlineData("--color=bad", 0)]
    [InlineData("--color=bad --color=never", 0)]
    [InlineData("--color=never --colour=bad", 0)]
    public async Task InvalidModesStopBeforeReading(string flags, int status)
    {
        var host = new MockFileSystem { BeforeListDirectory = _ => Assert.Fail("Unexpected listing") };
        var tool = UnixToolRegistry.All.Factories["grep"](BuildInvocation("grep", [.. flags.Split(' '), "a", "."]));
        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(0, host.ReadCallCount);
        if (status == 0)
        {
            Assert.StartsWith("Usage: grep", host.GetOutput(FileDescriptor.StdOut));
            Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        }
        else
        {
            Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
            Assert.Contains("--directories", host.GetOutput(FileDescriptor.StdErr));
        }
    }

    [Theory]
    [InlineData("-1 -2 x", "1\n2\nx\n4\n5\n")]
    [InlineData("-1 -C0 x", "x\n")]
    [InlineData("-C0 -1 x", "2\nx\n4\n")]
    [InlineData("-A0 -1 x", "2\nx\n")]
    [InlineData("-1 -A0 x", "2\nx\n")]
    [InlineData("-B0 -1 x", "x\n4\n")]
    [InlineData("-1 -B0 x", "x\n4\n")]
    [InlineData("-n1C0 x", "4:x\n")]
    [InlineData("-1n2 x", "2-1\n3-2\n4:x\n5-4\n6-5\n")]
    [InlineData("-n12 x", "1-0\n2-1\n3-2\n4:x\n5-4\n6-5\n7-6\n")]
    [InlineData("-1e1", "0\n1\n2\n")]
    [InlineData("-e 1", "1\n")]
    public async Task NumericContextRespectsClustersAndExplicitSides(string arguments, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("0\n1\n2\nx\n4\n5\n6\n");

        Assert.Equal(0, await Options(arguments).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-UU --binary --color=never --colour=never x", "x\r\n")]
    [InlineData("--colour=always --color=never x", "x\r\n")]
    [InlineData("--color=auto -TT x", "x\r\n")]
    [InlineData("-THZ x", "(standard input)\0\tx\r\n")]
    [InlineData("--initial-tab -nb x", "                  2:                  2:\tx\r\n")]
    [InlineData("-TnHc x", "(standard input):1\n")]
    [InlineData("-- -1", "-1\n")]
    [InlineData("-e -1", "-1\n")]
    public async Task NonterminalInputKeepsCarriageReturnsAndUnknownLength(string arguments, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("a\nx\r\n-1\n");

        Assert.Equal(0, await Options(arguments).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-Tnb x a", " 2: 2:\txx\n")]
    [InlineData("-THnbZ x a", "a\0 2: 2:\txx\n")]
    [InlineData("-Tnbo x a", " 2: 2:\tx\n 2: 3:\tx\n")]
    [InlineData("-TnB1 x a", " 1-\ta\n 2:\txx\n")]
    public async Task InitialTabAlignsToOpenedSize(string arguments, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "a\nxx\n1234\n");

        Assert.Equal(0, await Options(arguments).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-F", true, 3)]
    [InlineData("--line-buffered", true, 5)]
    [InlineData("-F", false, 1)]
    public async Task FileOutputStopsAtFirstClosureAndBatchesWithinARead(
        string options, bool open, int writes)
    {
        var host = new MockFileSystem { AppendRemainsOpen = open };
        host.AddFile("/input", "x1\nx2\nx3\nx4\nx5");

        Assert.Equal(open ? 0 : 141, await Options($"{options} x /input").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(open ? "x1\nx2\nx3\nx4\nx5\n" : "x1\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(writes, host.AppendCallCount);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task LineBufferedStopsBetweenMatchesInTheSameRecord()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult("xxx\n"u8.ToArray(), ByteReadResult.Success(4, true));
        host.EnqueueAppendResult(DescriptorWriteResult.Closed);

        Assert.Equal(141, await Options("--line-buffered --line-buffered -o x").ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("x\n"u8.ToArray(), Assert.Single(host.Appends).Content);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Theory]
    [InlineData("-Dread --devices=skip x pipe", false)]
    [InlineData("--devices=skip -D read x pipe", true)]
    public async Task DevicesSelectsWhetherToOpenAnExplicitFifo(string arguments, bool read)
    {
        var host = new TestOperationVisitor([])
        {
            RecordAppends = true,
            PathResolutions = [FilePathResolutionResult.Success(FilePathInfo.FromKind(FilePathKind.Fifo))
                with { File = FileSnapshotResult.NotFile(FilePathKind.Fifo) }],
            OpenFifoOverride = read ? (_, _) => Task.FromResult(FileOpenResult.Opened(new FileDescriptor(3), null)) : null
        };
        if (read)
        {
            host.EnqueueByteReadResult("x\n"u8.ToArray(), ByteReadResult.Success(2, true));
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
            host.EnqueueCloseDescriptor();
        }

        Assert.Equal(read ? 0 : 1, await Options(arguments).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(read ? 1 : 0, host.ClosedDescriptors.Count);
        Assert.Equal(read ? 1 : 0, host.Appends.Count);
    }

    private static Grep Options(string arguments) =>
        Assert.IsType<Grep>(SearchTestTools.ParseGrep(BuildInvocation("grep", ["-F", .. arguments.Split(' ')])));
}
