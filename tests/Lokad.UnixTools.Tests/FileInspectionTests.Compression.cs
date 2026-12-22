using System.IO.Compression;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tests;

public sealed partial class FileInspectionTests
{
    // A name-free gzip member for "abc\n" with mtime zero and OS unknown.
    private const string GzipText = "1f8b08000000000002ff4b4c4ae602004e81884704000000";
    private const string Wrapper = "gzip compressed data, max compression, original size modulo 2^32 4";
    private const string WithWrapper = "ASCII text (" + Wrapper + ")";

    [Theory]
    [InlineData("-z", WithWrapper)]
    [InlineData("--uncompress", WithWrapper)]
    [InlineData("-zz", WithWrapper)]
    [InlineData("-z -z", WithWrapper)]
    [InlineData("--uncompress-noreport", "ASCII text")]
    [InlineData("-Z", "ASCII text")]
    [InlineData("-ZZ", "ASCII text")]
    [InlineData("-Zz", "ASCII text")]
    [InlineData("-zZ", "ASCII text")]
    [InlineData("-z -Z -z", "ASCII text")]
    [InlineData("-Zi", "text/plain; charset=us-ascii")]
    [InlineData("-iz", "text/plain; charset=us-ascii compressed-encoding=application/gzip; charset=binary")]
    [InlineData("--mime-type -z", "text/plain")]
    [InlineData("-z --mime-encoding", "us-ascii")]
    public async Task NoReportDominatesBothOrdersAndPreservesMimeSelection(string flags, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/input", Convert.FromHexString(GzipText));
        var tool = ParseFile(["-b", .. flags.Split(' '), "input"], FileDescriptor.StdErr);
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected + "\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(1, host.ReadCallCount);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-z", "789c4b4c4ae60200037e0131", "ASCII text (zlib compressed data)")]
    [InlineData("-Z", "6162630a", "ASCII text")]
    [InlineData("-Z", "1f8b08000000000002ff03000000000000000000", "empty")]
    [InlineData("-Zi", "1f8b08000000000002ff03000000000000000000", "application/x-empty; charset=binary")]
    [InlineData("-Z", "1f8b08000000000002ff636004006922de3602000000", "data")]
    [InlineData("-Z", "1f8b08000000000002ff4b4c4a0600c241243503000000", "ASCII text, with no line terminators")]
    [InlineData("-Z", "1f8b08000000000002ff4b4c4ae6e502004274b5ec05000000", "ASCII text, with CRLF line terminators")]
    [InlineData("-Z", "1f8b08000000000002ff93efe6600001a6ffde3e5ecf9818fc1a3bdc59807c0060aa74dd18000000", Wrapper)]
    [InlineData("-Z", "1f8b0800", "ERROR:[zlib: File too short]")]
    [InlineData("-Zi", "1f8b0800", "application/x-decompression-error-zlib-File-too-short")]
    [InlineData("-Z", "1f8b08000000000002ff4b4c4ae60200", "ASCII text")]
    [InlineData("-Z", "1f8b08000000000002ffffffffff", "ERROR:[zlib: invalid compressed data]")]
    public async Task DecodedStdinIsInspectedOnceEvenForShortOrNestedMembers(string flags, string hex, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes(Convert.FromHexString(hex));
        var tool = ParseFile(["-b", flags, "-"], FileDescriptor.StdErr);
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected + "\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(1, host.ReadCallCount);
    }

    [Theory]
    [InlineData("-b", Wrapper)]
    [InlineData("-bz", WithWrapper)]
    [InlineData("-bZ", "ASCII text")]
    public async Task FirstListFixesCompressionSettingsForLaterInputs(string flags, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/a.gz", Convert.FromHexString(GzipText));
        host.AddFile("/list", "a.gz\n");
        var tool = ParseFile([flags, "-flist", "-z", "-flist", "-Z", "-flist", "-z", "a.gz"], FileDescriptor.StdErr);
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(string.Concat(Enumerable.Repeat(expected + "\n", 4)), host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(CompressionLevel.Optimal)]
    [InlineData(CompressionLevel.NoCompression)]
    public async Task BoundsBothCompressedAndDecodedSamples(CompressionLevel level)
    {
        var budget = new MemoryGovernor(512 * 1024);
        var host = new MockFileSystem { MemoryBudget = budget };
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, level, leaveOpen: true))
        {
            gzip.Write(Enumerable.Repeat((byte)'a', 8192).ToArray());
            gzip.Write(new byte[1024 * 1024]);
        }
        host.AddFile("/a.gz", buffer.ToArray());
        var tool = ParseFile(["-bZ", "a.gz"], FileDescriptor.StdErr);
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("ASCII text\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(Math.Min(8192, buffer.Length), host.ReadBytesConsumed);
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public async Task RefusingInflaterMemoryClosesInputAndStopsInspection()
    {
        var budget = new MemoryGovernor(128 * 1024);
        var host = new MockFileSystem { MemoryBudget = budget };
        host.AddFile("/a", Convert.FromHexString(GzipText));
        host.AddFile("/b", "unread");
        var tool = ParseFile(["-bZ", "a", "b"], FileDescriptor.StdErr);
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("shared memory budget exhausted", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal(1, host.ReadCallCount);
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public async Task ClosedOutputAfterCompressedListLeavesPositionalFileUnread()
    {
        var host = new MockFileSystem { AppendRemainsOpen = false };
        host.AddFile("/list", "a\n");
        host.AddFile("/a", Convert.FromHexString(GzipText));
        host.AddFile("/b", "unread");
        var tool = ParseFile(["-bZ", "-flist", "b"], FileDescriptor.StdErr);
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("ASCII text\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(2, host.ReadCallCount);
        Assert.Equal(0, host.OpenFileCount);
    }
}
