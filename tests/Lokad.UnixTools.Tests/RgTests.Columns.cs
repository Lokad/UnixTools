using System.Text;
using System.Text.Json;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tools.Rg;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    [Theory]
    [InlineData("-rXX -M2", "[Omitted long line with 2 matches]\n[Omitted long line with 1 matches]\n")]
    [InlineData("-M2 -rXX", "[Omitted long line with 2 matches]\n[Omitted long line with 1 matches]\n")]
    [InlineData("-M2 -rXX -U", "[Omitted long line with 2 matches]\n[Omitted long line with 1 matches]\n")]
    [InlineData("-M2 -rXX --max-columns-preview", "XX [... 1 more match]\nXX [... 0 more matches]\n")]
    [InlineData("-M1 -orXX", "[Omitted long matching line]\n[Omitted long matching line]\n[Omitted long matching line]\n")]
    [InlineData("-M2", "[Omitted long matching line]\na\n")]
    public Task ReplacementNoticesCountTheExistingMatches(string flags, string expected) =>
        CheckRecordsAsync("a a\na\n", 0, expected, [.. flags.Split(' '), "a"]);

    [Theory]
    [InlineData("3:éred red\n", "-bb")]
    [InlineData("2:3:éred red\n", "--column", "--column")]
    [InlineData("2:3:3:éred red\n", "--column", "--byte-offset")]
    [InlineData("3:3:éred red\n", "-N", "--column", "-b")]
    [InlineData("éred red\n", "-b", "--column", "--no-column", "--no-byte-offset")]
    [InlineData("1-0-é\n2:3:5:red\n2:7:9:red\n3-13-blue\n", "--column", "-boC1")]
    [InlineData("1-0-é\n2:3:5:red\n2:7:9:red\n3-13-blue\n", "--column", "-UboC1")]
    [InlineData("1:0:é\n3:13:blue\n", "--column", "-bv")]
    [InlineData("1:0:é\n3:13:blue\n", "--column", "-Ubv")]
    public async Task Rg_SplitReadsPreserveByteOffsetsAndColumns(string expected, params string[] options)
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = 1 };
        host.SetStandardInput("é\néred red\nblue\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", [.. options, "red", "-"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-UFb", "2:2:2:red\n3:2:6:blue\n")]
    [InlineData("-UFbo", "2:2:3:ed\n3:2:3:bl\n")]
    public async Task Rg_MultilinePositionsUseTheStartOfEachMatch(string options, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/input", "z\nred\nblue\nz\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", options, "--column", "ed\nbl", "/input")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    // Expected text was checked against native ripgrep 15.2.0.
    [Theory]
    [InlineData("-M5", "hit\n[Omitted long matching line]\n")]
    [InlineData("-M+5", "hit\n[Omitted long matching line]\n")]
    [InlineData("-M 5", "hit\n[Omitted long matching line]\n")]
    [InlineData("--max-columns 5", "hit\n[Omitted long matching line]\n")]
    [InlineData("--max-columns=5", "hit\n[Omitted long matching line]\n")]
    [InlineData("-max-columns=5", "hit\n[Omitted long matching line]\n")]
    [InlineData("-M5 -M0", "hit\nhit longer hit\n")]
    [InlineData("-M0 --max-columns 5", "hit\n[Omitted long matching line]\n")]
    [InlineData("-M5 --max-columns-preview", "hit\nhit l [... omitted end of long line]\n")]
    [InlineData("-M5 --max-columns-preview --no-max-columns-preview", "hit\n[Omitted long matching line]\n")]
    [InlineData("-M5 --no-max-columns-preview --max-columns-preview", "hit\nhit l [... omitted end of long line]\n")]
    [InlineData("--max-columns-preview", "hit\nhit longer hit\n")]
    [InlineData("--no-max-columns-preview", "hit\nhit longer hit\n")]
    [InlineData("-M18446744073709551615", "hit\nhit longer hit\n")]
    public async Task Rg_ColumnOptionsApplyInOrder(string options, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("hit\nhit longer hit\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", [.. options.Split(' '), "hit", "-"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("hit\n", "-M3", "[Omitted long matching line]\n")]
    [InlineData("hit", "-M3", "hit\n")]
    [InlineData("hit\n", "-M4", "hit\n")]
    [InlineData("hit\r\n", "-M4", "[Omitted long matching line]\n")]
    [InlineData("hit\r\n", "-M5", "hit\r\n")]
    [InlineData("hit\n", "-M3 -o", "hit\n")]
    [InlineData("hit\n", "-M2 -o", "[Omitted long matching line]\n")]
    [InlineData("hit\n", "-M2 -o --max-columns-preview", "hi [... 0 more matches]\n")]
    public async Task Rg_ColumnThresholdUsesOriginalPrintedBytes(string input, string options, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput(input);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", [.. options.Split(' '), "hit", "-"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("é")]
    [InlineData("á")]
    [InlineData("👩‍💻")]
    [InlineData("🇫🇷")]
    public async Task Rg_ColumnPreviewsKeepGraphemeClusters(string first)
    {
        var host = new MockFileSystem();
        host.SetStandardInput(first + " hit\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-M1", "--max-columns-preview", "hit", "-")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(first + " [... omitted end of long line]\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_ColumnPreviewWaitsForTheWholeCombiningSequence()
    {
        var first = "a" + new string('\u0301', 150);
        var host = new MockFileSystem();
        host.SetStandardInput(first + " hit\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-M1", "--max-columns-preview", "hit", "-")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(first + " [... omitted end of long line]\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Rg_ColumnLimitsCoverBufferedLoadedAndStreamingFiles(bool buffered, bool sizeKnown)
    {
        var host = new MockFileSystem { PreparedReadsAreBuffered = buffered, PreparedReadSizeKnown = sizeKnown };
        host.AddFile("/input", "xxxxxxxxxx\nhit\nyyyyyyyyyy\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-M5", "-n", "-C1", "hit", "/input")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("1-[Omitted long context line]\n2:hit\n3-[Omitted long context line]\n",
            host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-c", "2\n")]
    [InlineData("-co", "3\n")]
    [InlineData("-q", "")]
    [InlineData("-l", "<stdin>\n")]
    [InlineData("-o", "hit\nhit\nhit\n")]
    [InlineData("-U", "hit\n[Omitted long matching line]\n")]
    public async Task Rg_ColumnLimitsPreserveSearchModes(string mode, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("hit\nhit longer hit\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-M5", mode, "hit", "-")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_ColumnLimitsDoNotAlterJsonRecords()
    {
        var host = new MockFileSystem();
        host.SetStandardInput("hit longer hit\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-M1", "--json-flat", "hit", "-")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        using var record = JsonDocument.Parse(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("hit longer hit\n", record.RootElement.GetProperty("line").GetString());
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_ColumnLimitClusterDoesNotConsumeCaseOrEncodingOptions()
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes([.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes("hit longer\n")]);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            "-iM5", "-Eutf-16le", "-max-columns-preview", "HIT", "-")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("hit l [... omitted end of long line]\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_ColumnPreviewRejectsUnicodeWorkBeyondItsAllowance()
    {
        const int CombiningMarkCount = 2000;
        const long MemoryBudgetBytes = 16 * 1024;
        var bytes = Encoding.UTF8.GetBytes("a" + new string('\u0301', CombiningMarkCount) + " hit\n");
        var host = new MockFileSystem { MemoryBudget = new MemoryGovernor(MemoryBudgetBytes) };
        host.SetStandardInputBytes(bytes);
        using var budget = new Rg.SearchBudget(host.MemoryBudget);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-M1", "--max-columns-preview", "hit", "-")));

        Assert.Equal(2, await tool.ExecuteAsync(host, budget, CancellationToken.None));
        Assert.Contains("Shared memory budget exhausted", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
    }

    // Malformed sequences stand alone; a valid U+FFFD still joins a combining mark.
    [Theory]
    [InlineData("FF", "1", "FF")]
    [InlineData("FFCC81", "1", "FF")]
    [InlineData("FFCC81", "2", "FFCC81")]
    [InlineData("E282CC81", "1", "E282")]
    [InlineData("FFE2808DF09F91A9", "1", "FF")]
    [InlineData("D880FF", "1", "D880")]
    [InlineData("61CC81FFCC81", "2", "61CC81FF")]
    [InlineData("EFBFBDCC81", "1", "EFBFBDCC81")]
    public async Task Rg_ColumnPreviewsPreserveMalformedRawBytes(string inputHex, string width, string prefixHex)
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes([.. Convert.FromHexString(inputHex), .. " hit\n"u8.ToArray()]);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-Enone", "-M" + width, "--max-columns-preview", "hit", "-")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        byte[] expected = [.. Convert.FromHexString(prefixHex), .. " [... omitted end of long line]\n"u8.ToArray()];
        Assert.Equal(expected, host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_ColumnPreviewsKeepMalformedBoundariesAcrossDecodeWindows()
    {
        var first = Encoding.UTF8.GetBytes("a" + new string('\u0301', 31));
        var host = new MockFileSystem();
        host.SetStandardInputBytes([.. first, 0xe2, 0x82, .. "\u0301 hit\n"u8.ToArray()]);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-Enone", "-M2", "--max-columns-preview", "hit", "-")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        byte[] expected = [.. first, 0xe2, 0x82, .. " [... omitted end of long line]\n"u8.ToArray()];
        Assert.Equal(expected, host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("-0")]
    [InlineData("nope")]
    [InlineData("")]
    [InlineData("2.5")]
    [InlineData(" 5")]
    [InlineData("18446744073709551616")]
    public async Task Rg_RejectsInvalidColumnLimitsBeforeReading(string value)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsAssignableFrom<IShellTool>(SearchTestTools.ParseRg(BuildInvocation("rg", "--max-columns=" + value, "hit", "/missing")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("max-columns", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.ReadCallCount);
    }
}
