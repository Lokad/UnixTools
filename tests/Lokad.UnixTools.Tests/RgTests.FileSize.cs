using Lokad.ContentAddr;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Tests.EndToEnd;
using Lokad.UnixTools.Tools.Rg;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rg_MaxFileSizeSearchesTheSnapshotThatPassedTheFilter(bool buffered)
    {
        var host = new MockFileSystem { PreparedReadsAreBuffered = buffered };
        host.AddFile("/first", "hit\n");
        host.AddFile("/trigger", "");
        host.AfterResolveFiles = () =>
        {
            // Filtering and opening must use the captured version even if the path is replaced.
            host.AddFile("/first", "hit hit\n");
        };
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation(
            "rg", "--max-filesize", "4", "hit", "/first", "/trigger")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("/first:hit\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Rg_MaxFileSizeFiltersOnlyDiscoveredFiles(bool listFiles, bool explicitPaths)
    {
        await using var fileSystem = new RgTestHost();
        await fileSystem.AddFileAsync("/small.txt", "needle");
        await fileSystem.AddFileAsync("/exact.txt", "needle\n");
        await fileSystem.AddFileAsync("/nested/large.txt", "needle!\n");
        string[] paths = explicitPaths ? ["/small.txt", "/exact.txt", "/nested/large.txt"] : ["/"];
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation(
            "rg", ["--max-filesize", "7", listFiles ? "--files" : "needle", .. paths])));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));

        string[] expected = explicitPaths
            ? ["/exact.txt", "/nested/large.txt", "/small.txt"]
            : ["/exact.txt", "/small.txt"];
        Assert.Equal(listFiles ? expected : expected.Select(name => name == "/nested/large.txt" ? name + ":needle!" : name + ":needle"),
            fileSystem.GetOutput(FileDescriptor.StdOut).Split('\n', StringSplitOptions.RemoveEmptyEntries).Order());
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("0", 0L)]
    [InlineData("1K", 1024L)]
    [InlineData("1k", 1024L)]
    [InlineData("3M", 3L * 1024 * 1024)]
    [InlineData("1m", 1024L * 1024)]
    [InlineData("1G", 1024L * 1024 * 1024)]
    [InlineData("1g", 1024L * 1024 * 1024)]
    [InlineData("9007199254740991K", 9223372036854774784L)]
    [InlineData("8796093022207M", 9223372036853727232L)]
    [InlineData("8589934591G", 9223372035781033984L)]
    public async Task Rg_MaxFileSizeListingUsesExactByteCounts(string value, long bytes)
    {
        var store = new MemoryStore();
        var blob = new ObservedBlob(store[(await store.WriteAsync("needle\n"u8.ToArray(), CancellationToken.None)).Hash],
            delayOpen: false);
        await using var fileSystem = new RgTestHost(TreeSource.Source(
            TreeSource.BlobFile("exact.txt", bytes, blob),
            TreeSource.BlobFile("large.txt", bytes + 1, blob)));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--files", "--max-filesize=" + value, "/")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));

        Assert.Equal("/exact.txt\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, blob.OpenCount);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(200L * 1024 * 1024)]
    public async Task Rg_MaxFileSizeSkipsBlobBeforeReadingOrCheckingHardLimit(long size)
    {
        var store = new MemoryStore();
        var blob = new ObservedBlob(store[(await store.WriteAsync("needle\n"u8.ToArray(), CancellationToken.None)).Hash],
            delayOpen: false);
        await using var fileSystem = new RgTestHost(TreeSource.Source(TreeSource.BlobFile("large.txt", size, blob)));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--max-filesize", "6", "needle", "/")));

        Assert.Equal(1, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));

        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, blob.OpenCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rg_MaxFileSizeUsesHostSizeBeforeOpeningFiles(bool listFiles)
    {
        var host = new MockFileSystem();
        host.AddFile("/host.txt", "needle!\n");
        host.AddReadOpenError("/host.txt", "must not be opened\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation(
            "rg", "--max-filesize", "7", listFiles ? "--files" : "needle", "/")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(1, 200L * 1024 * 1024)]
    [InlineData(5, 110L * 1024 * 1024)]
    public async Task Rg_LargeAdvertisedFilesCanStreamWithinTheBudget(int count, long size)
    {
        var store = new MemoryStore();
        var blob = new ObservedBlob(store[(await store.WriteAsync("needle\n"u8.ToArray(), CancellationToken.None)).Hash],
            delayOpen: false);
        await using var fileSystem = new RgTestHost(TreeSource.Source([
            .. Enumerable.Range(0, count).Select(index => TreeSource.BlobFile($"file-{index}.txt", size, blob))]));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation(
            "rg", "--max-filesize", "9223372036854775807", "needle", "/")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Equal(count, fileSystem.GetOutput(FileDescriptor.StdOut).Count(c => c == '\n'));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(count, blob.OpenCount);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-1")]
    [InlineData("+1")]
    [InlineData("-0")]
    [InlineData("1.5M")]
    [InlineData("1KB")]
    [InlineData("1T")]
    [InlineData("K")]
    [InlineData(" 1")]
    [InlineData("1 ")]
    [InlineData("1\t")]
    [InlineData("1\r")]
    [InlineData("1\n")]
    [InlineData("1 M")]
    [InlineData("9223372036854775808")]
    [InlineData("9007199254740992K")]
    [InlineData("8796093022208M")]
    [InlineData("8589934592G")]
    public async Task Rg_MaxFileSizeRejectsInvalidValues(string value)
    {
        await using var fileSystem = new RgTestHost();
        var tool = SearchTestTools.ParseRg(BuildInvocation("rg", "--max-filesize=" + value, "needle", "/"));
        Assert.NotNull(tool);

        Assert.Equal(2, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("--max-filesize", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_MaxFileSizeFiltersBeforeFileCountLimit()
    {
        var files = Enumerable.Range(0, SearchTestTools.FileLimit + 1)
            .Select(index => ($"/large/file-{index:D4}.txt", "xx"))
            .Append(("/target.txt", "x"));
        await using var result = await EndToEndHarness.RunScriptAsync(
            "rg --max-filesize 1 x /", EndToEndHarness.BuildTree(files));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("/target.txt:x\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("printf 'needle\\n' | rg --max-filesize 0 needle")]
    [InlineData("printf 'needle\\n' | rg --max-filesize=0 needle -")]
    [InlineData("rg --max-filesize 0 needle < /input")]
    [InlineData("rg --max-filesize 0 -f /patterns < /input")]
    public async Task Rg_MaxFileSizeDoesNotFilterStdinOrPatternFiles(string script)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script,
            EndToEndHarness.BuildTree([("/input", "needle\n"), ("/patterns", "needle\n")]));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("needle\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }
}
