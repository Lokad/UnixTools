using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tools.Rg;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    [Theory]
    [InlineData("a\nb\0a\n\0last a\n\0", "-F")]
    [InlineData("a\nb\0a\n\0last a\n\0", "-U")]
    [InlineData("a\0a\0a\0a\0", "-Fo")]
    [InlineData("\0", "-Fv")]
    [InlineData("2\0", "-c", "-m2")]
    [InlineData("<stdin>:3\0", "-Hc")]
    [InlineData("<stdin>\0", "-l")]
    [InlineData("1:1:0:a\nb\03:1:5:a\n\04:2:8:last a\n\0", "-nb", "--column")]
    [InlineData("1:1:0:a\nb\03:1:5:a\n\04:2:8:last a\n\0", "-Unb", "--column")]
    public async Task Rg_NullDataSeparatesRecordsAndPreservesLf(string output, params string[] options)
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = 1 };
        host.SetStandardInput("a\nb\0\0a\n\0last a\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            ["--null-data", "--null-data", .. options, "a", "-"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-Fx", "a", "a\0")]
    [InlineData("-x", "a", "a\0")]
    [InlineData("-Fx", "a\nb", "a\nb\0")]
    [InlineData("-o", "a\nb", "a\nb\0")]
    [InlineData("-F", "a", "a\nb\0x\na\0a\n\0a\0")]
    public async Task Rg_NullDataMatchesAgainstTheCompleteDecodedRecord(string options, string pattern, string output)
    {
        var host = new MockFileSystem();
        host.AddFile("/input.gz", GzipBytes(EncodeSearchInput("utf-16le", true, "a\nb\0x\na\0a\n\0a\0")));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            "--null-data", "-z", options, pattern, "/input.gz")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Rg_NullDataKeepsAllRecordsInAFailedWindow()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueByteReadResult("a\0ab\0"u8.ToArray(), ByteReadResult.Failure(5, new OperationError("failed\n"), true));
        for (var index = 0; index < 3; index++)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            "--null-data", "-Enone", "-F", "a", "-")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("a\0ab\0"u8.ToArray(), host.Appends.Where(a => a.Descriptor == FileDescriptor.StdOut)
            .SelectMany(a => a.Content).ToArray());
        Assert.Equal(FileDescriptor.StdErr, host.Appends[^1].Descriptor);
        Assert.Empty(host.ClosedDescriptors);
    }

    [Fact]
    public async Task Rg_NullDataSeparatesContextGroupsAndLeavesUnreadInput()
    {
        var memory = new MemoryGovernor(512 * 1024);
        var host = new MockFileSystem { MemoryBudget = memory };
        host.SetStandardInput("hit\0\0skip\0before\0hit\0after\0remaining\0");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            "--null-data", "-FC1", "-m2", "hit", "-")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("hit\0\0--\0before\0hit\0after\0", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, memory.ReservedBytes);
        var next = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--null-data", "-Fxq", "remaining", "-")));
        Assert.Equal(0, await next.ExecuteAsync(host, CancellationToken.None));
    }
}
