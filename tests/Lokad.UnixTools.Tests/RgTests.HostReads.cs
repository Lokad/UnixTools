using Lokad.UnixTools.Tools.Rg;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    [Theory]
    [InlineData(3)]
    [InlineData(22)]
    [InlineData(65536)]
    public async Task FixedCountAcrossFileWindowsPreservesBomAndFinalRecord(int window)
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = window };
        host.AddFile("/input", "\uFEFFmatch match\r\nmiss\nmatch\n" + new string('x', 65535) + "match");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-Fc", "match", "/input")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("3\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rg_SearchesShortBorrowedWindowsWithoutSkippingTheFirstPrefix(bool buffered)
    {
        var host = new MockFileSystem { PreparedReadsAreBuffered = buffered, MaximumReadWindowBytes = 3 };
        host.AddFile("/input", "match\nother\nmatch\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-F", "match", "/input")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("match\nmatch\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-o", true, true, 16, "match")]
    [InlineData("-o", false, true, 16, "match")]
    [InlineData("-o", false, true, 1024 * 1024, "match")]
    [InlineData("-o", false, false, 16, "match")]
    [InlineData("-co", true, true, 16, "1")]
    [InlineData("-c", false, true, 16, "1")]
    [InlineData("-Uc", false, true, 1024 * 1024, "1")]
    [InlineData("-Uo", false, false, 16, "match")]
    public async Task Rg_SearchesThroughAHostWithoutFileTree(
        string arguments, bool buffered, bool knownSize, int length, string expected)
    {
        var host = new MockFileSystem { PreparedReadsAreBuffered = buffered, PreparedReadSizeKnown = knownSize };
        host.AddFile("/input", "match\n" + new string('a', length));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", arguments, "match", "/input")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(expected + "\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
        if (!buffered && knownSize && length < 1024 * 1024)
            Assert.True(host.ReadCallCount > 0);
    }

    [Theory]
    [InlineData("-F", true, true)]
    [InlineData("-F", false, true)]
    [InlineData("-F", false, false)]
    [InlineData("-c", false, true)]
    [InlineData("-U", false, true)]
    public async Task Rg_RespectsHostReadOpenFailures(string option, bool buffered, bool knownSize)
    {
        const string detail = "read rejected \r\n\n";
        var host = new MockFileSystem { PreparedReadsAreBuffered = buffered, PreparedReadSizeKnown = knownSize };
        host.AddFile("/input", "match\n");
        host.AddReadOpenError("/input", detail);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", option, "match", "./input")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal($"rg: ./input: {detail}", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, host.ReadCallCount);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Rg_ClosesHostDescriptorsAfterReadCancellation(bool buffered, bool knownSize)
    {
        using var cancellation = new CancellationTokenSource();
        var host = new MockFileSystem
        {
            PreparedReadsAreBuffered = buffered,
            PreparedReadSizeKnown = knownSize,
            BeforeRead = cancellation.Cancel
        };
        host.AddFile("/input", "match\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "match", "/input")));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, cancellation.Token));

        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Rg_ClosesLargeHostDescriptorAfterUnexpectedReadFailure()
    {
        var failure = new InvalidOperationException("read failed");
        var host = new MockFileSystem
        {
            PreparedReadsAreBuffered = false,
            PreparedReadSizeKnown = false,
            BeforeRead = () => throw failure
        };
        host.AddFile("/input", "match\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "match", "/input")));

        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(
            () => tool.ExecuteAsync(host, CancellationToken.None)));

        Assert.Equal(0, host.OpenFileCount);
    }
}
