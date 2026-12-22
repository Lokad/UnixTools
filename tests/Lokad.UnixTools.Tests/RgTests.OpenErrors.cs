using Lokad.ContentAddr;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Tools.Rg;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Tree;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    [Theory]
    [InlineData(false, "missing")]
    [InlineData(false, "permission")]
    [InlineData(false, "io")]
    [InlineData(true, "missing")]
    [InlineData(true, "permission")]
    [InlineData(true, "io")]
    public async Task Rg_UnavailableSearchBlobReturnsError(bool large, string failure)
    {
        const string detail = "provider refused \r\n\n";
        var store = new MemoryStore();
        var blob = new ObservedBlob(store[(await store.WriteAsync("x\n"u8.ToArray(), CancellationToken.None)).Hash], delayOpen: false)
        {
            OpenFailure = failure switch
            {
                "missing" => new MissingPathException(detail),
                "permission" => new PermissionDeniedException(detail),
                "io" => new IOException(detail),
                _ => throw new ArgumentOutOfRangeException(nameof(failure))
            }
        };
        await using var fileSystem = new RgTestHost(TreeSource.Source(TreeSource.BlobFile("bad.txt", large ? 1024 * 1024 : 2, blob)));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "x", "./bad.txt")));

        Assert.Equal(2, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));

        Assert.Equal($"rg: ./bad.txt: {detail}", fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(1, blob.OpenCount);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Rg_OnlyQuietMatchOverridesEarlierOpenError(bool large, bool quiet)
    {
        var store = new MemoryStore();
        var blob = new ObservedBlob(store[(await store.WriteAsync("x\n"u8.ToArray(), CancellationToken.None)).Hash], delayOpen: false)
        {
            OpenFailure = new MissingPathException("gone")
        };
        // Both reads are deferred, so the first failure is selected before the match.
        var good = store[(await store.WriteAsync("x\n"u8.ToArray(), CancellationToken.None)).Hash];
        await using var fileSystem = new RgTestHost(TreeSource.Source(
            TreeSource.BlobFile("bad.txt", large ? 1024 * 1024 : 2, blob),
            TreeSource.BlobFile("good.txt", 2, good)));
        var args = quiet ? new[] { "-q", "x", "/bad.txt", "/good.txt" } : new[] { "x", "/bad.txt", "/good.txt" };
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", args)));

        Assert.Equal(quiet ? 0 : 2, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));

        Assert.Equal("rg: /bad.txt: gone\n", fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(quiet ? string.Empty : "/good.txt:x\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(1, blob.OpenCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rg_OpenErrorKeepsEarlierMatchingOutput(bool large)
    {
        var store = new MemoryStore();
        var content = store[(await store.WriteAsync("x\n"u8.ToArray(), CancellationToken.None)).Hash];
        var bad = new ObservedBlob(content, delayOpen: false) { OpenFailure = new MissingPathException("gone") };
        var size = large ? 1024 * 1024 : 2;
        await using var fileSystem = new RgTestHost(TreeSource.Source(
            TreeSource.BlobFile("good.txt", size, content),
            TreeSource.BlobFile("bad.txt", size, bad)));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "x", "/good.txt", "/bad.txt")));

        Assert.Equal(2, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));

        Assert.Equal("/good.txt:x\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("rg: /bad.txt: gone\n", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_QuietMatchIgnoresUnselectedSpeculativeOpenFailure()
    {
        var store = new MemoryStore();
        var content = store[(await store.WriteAsync("x\n"u8.ToArray(), CancellationToken.None)).Hash];
        var bad = new ObservedBlob(content, delayOpen: false) { OpenFailure = new MissingPathException("gone") };
        await using var fileSystem = new RgTestHost(TreeSource.Source(
            TreeSource.BlobFile("small.txt", 2, bad),
            TreeSource.BlobFile("large.txt", 1024 * 1024, content)));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-q", "x", "/large.txt", "/small.txt")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));

        Assert.Equal(1, bad.OpenCount);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Rg_UnexpectedOpenFailureStillPropagates(bool large)
    {
        var failure = new InvalidOperationException("unexpected");
        var store = new MemoryStore();
        var blob = new ObservedBlob(store[(await store.WriteAsync("x\n"u8.ToArray(), CancellationToken.None)).Hash], delayOpen: false)
        {
            OpenFailure = failure
        };
        await using var fileSystem = new RgTestHost(TreeSource.Source(TreeSource.BlobFile("bad.txt", large ? 1024 * 1024 : 2, blob)));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "x", "/bad.txt")));

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));

        Assert.Same(failure, thrown);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(false, "--no-messages", "")]
    [InlineData(true, "--no-messages", "")]
    [InlineData(false, "--json-flat", "rg: /bad.txt: gone\n")]
    public async Task Rg_OpenFailureRetainsDiagnosticMode(bool large, string option, string expectedError)
    {
        var store = new MemoryStore();
        var blob = new ObservedBlob(store[(await store.WriteAsync("x\n"u8.ToArray(), CancellationToken.None)).Hash], delayOpen: false)
        {
            OpenFailure = new MissingPathException("gone")
        };
        await using var fileSystem = new RgTestHost(TreeSource.Source(TreeSource.BlobFile("bad.txt", large ? 1024 * 1024 : 2, blob)));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", option, "x", "/bad.txt")));

        Assert.Equal(2, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));

        Assert.Equal(expectedError, fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
    }
}
