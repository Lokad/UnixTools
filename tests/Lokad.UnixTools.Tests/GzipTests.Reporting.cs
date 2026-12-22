using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed partial class GzipTests
{
    private const string ListingHeader = "         compressed        uncompressed  ratio uncompressed_name\n";
    private const string ListingRow = "                 23                   3 -66.7% ";
    private static byte[] HiMember() => Convert.FromHexString("1f8b08000000000002ffcbc8e402007a7a6fed03000000");

    [Theory]
    [InlineData("-ll", "--list", true)]
    [InlineData("-lt", "-ct", true)]
    [InlineData("-vl", "--quiet", false)]
    [InlineData("-ql", "-q", false)]
    public async Task RepeatedListUsesOneHeaderAndNeverCreatesFiles(string first, string last, bool showHeader)
    {
        var host = new MockFileSystem();
        host.AddFile("/f.gz", HiMember());
        host.AddFile("/other.tgz", HiMember());
        Assert.Equal(0, await RunAsync(host, "gunzip", first, last, "f", "other.tgz"));
        Assert.Equal((showHeader ? ListingHeader : "") + ListingRow + "f\n" + ListingRow + "other.tar\n"
            + (showHeader ? "                 46                   6 -366.7% (totals)\n" : ""),
            host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(HiMember(), host.ReadFileBytes("/f.gz"));
        Assert.False(host.FileExists("/other.tar"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    [InlineData(8192)]
    public async Task VerboseListAccountsForOptionalFieldsAndUsesHostTime(int window)
    {
        // "hi\n", with extra field, filename, comment and header checksum.
        var data = Convert.FromHexString("1f8b081e0000000002ff020068696f7468657200636f6d6d656e7400a160cbc8e402007a7a6fed03000000");
        var host = new MockFileSystem { MaximumReadWindowBytes = window };
        host.AddFile("/input.gz", data, DateTimeOffset.FromUnixTimeSeconds(1700000000));
        Assert.Equal(0, await RunAsync(host, "gzip", "-lq", "--verbose", "input.gz"));
        Assert.Equal("method  crc     date  time  " + ListingHeader
            + "defla ed6f7a7a Nov 14 22:13                  43                   3 -66.7% input\n",
            host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(data, host.ReadFileBytes("/input.gz"));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ListReadsEveryMemberBeforeWritingTheRow(bool invalid)
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        byte[] bytes = [.. HiMember(), .. HiMember()];
        if (invalid)
            bytes[^8] ^= 1;
        host.EnqueueByteReadResult(bytes, ByteReadResult.Success(bytes.Length, true));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        Assert.Equal(invalid ? 1 : 0, await RunAsync(host, "gzip", "-l", "-"));
        var result = Assert.Single(host.Appends);
        Assert.Equal(invalid ? FileDescriptor.StdErr : FileDescriptor.StdOut, result.Descriptor);
        if (!invalid)
            Assert.Equal(ListingHeader + "                 46                   6 -366.7% stdout\n",
                System.Text.Encoding.UTF8.GetString(result.Content));
        Assert.Empty(host.ClosedDescriptors);
        Assert.Empty(host.WritableOpenRequests);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ListStopsOnTerminalOutputBeforeResolvingLaterOperands(bool failed)
    {
        var host = new MockFileSystem
        {
            AppendRemainsOpen = false,
            AppendError = failed ? new OperationError("write failed\n") : null
        };
        host.AddFile("/f.gz", HiMember());
        Assert.Equal(failed ? 1 : 0, await RunAsync(host, "gzip", "-l", "f.gz", "unread.gz"));
        Assert.Single(host.ResolutionBatches);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-qvdt", "f.gz:\t OK\n")]
    [InlineData("-vqdt", "")]
    [InlineData("-qvdc", "f.gz:\t-66.7% -- replaced with stdout\n")]
    [InlineData("-vqdc", "")]
    [InlineData("-qvdk", "f.gz:\t-66.7% -- created f\n")]
    public async Task LastReportingOptionControlsProgress(string flags, string message)
    {
        var host = new MockFileSystem();
        host.AddFile("/f.gz", HiMember());
        Assert.Equal(0, await RunAsync(host, "gzip", flags, "f.gz"));
        Assert.Equal(message, host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(flags.Contains('c') ? "hi\n" : "", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(flags.Contains('k'), host.FileExists("/f"));
    }

    [Theory]
    [InlineData(true, "hi\n")]
    [InlineData(false, "hi\n")]
    [InlineData(true, "")]
    [InlineData(false, "")]
    public async Task NoNameOmitsFileNameAndTimeFromHeader(bool stdin, string content)
    {
        var host = new MockFileSystem();
        if (stdin)
            host.SetStandardInput(content);
        else
            host.AddFile("/input", content, DateTimeOffset.FromUnixTimeSeconds(1700000000));
        Assert.Equal(0, await RunAsync(host, "gzip", "-ncn", "--no-name", stdin ? "-" : "input"));
        var data = host.GetOutputBytes(FileDescriptor.StdOut);
        Assert.Equal(0, data[3] & 8);
        Assert.Equal(new byte[4], data[4..8]);
        AssertMember(data, System.Text.Encoding.UTF8.GetBytes(content));
    }
}
