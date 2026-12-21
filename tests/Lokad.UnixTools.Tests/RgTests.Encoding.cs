using System.Text;
using System.Text.Json;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tools.Rg;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    [Theory]
    [InlineData("utf-8", true, "")]
    [InlineData("utf-16le", true, "")]
    [InlineData("utf-16be", true, "")]
    [InlineData("utf-16le", false, "--encoding utf-16le")]
    [InlineData("utf-16be", false, "-Eutf-16be")]
    [InlineData("utf-16le", false, "-E utf-16")]
    [InlineData("utf-16le", false, "-encoding utf-16le")]
    [InlineData("utf-16le", false, "-encoding=utf-16le")]
    [InlineData("utf-16le", false, "-E=utf-16le")]
    [InlineData("windows-1252", false, "-Ewindows-1252")]
    [InlineData("windows-1252", false, "--encoding=CP1252")]
    public async Task Rg_DecodesSelectedEncodings(string encodingName, bool bom, string options)
    {
        var host = new MockFileSystem();
        host.AddFile("/input", EncodeSearchInput(encodingName, bom, "other\ncafé\r\n"));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg",
            [.. options.Split(' ', StringSplitOptions.RemoveEmptyEntries), "-n", "café", "/input"])));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("/input:2:café\r\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-Enone --no-encoding", true, 0)]
    [InlineData("--no-encoding -Enone", true, 1)]
    [InlineData("-Enone --encoding auto", true, 0)]
    [InlineData("-Enone -no-encoding", true, 0)]
    [InlineData("-no-encoding -Enone", true, 1)]
    [InlineData("-Eutf-16be -Eutf-16le", false, 0)]
    [InlineData("-Eutf-16le -Eutf-16be", false, 1)]
    [InlineData("-Ewindows-1252", true, 0)]
    public async Task Rg_EncodingOptionsApplyInOrderAndBomOverridesTheCodec(string options, bool bom, int status)
    {
        var host = new MockFileSystem();
        host.AddFile("/input", EncodeSearchInput("utf-16le", bom, "café\n"));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", [.. options.Split(' '), "café", "/input"])));

        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(status == 0 ? "/input:café\n" : "", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-Eshift-jis", 1)]
    [InlineData("-iEshift-jis", 0)]
    [InlineData("-i --encoding shift-jis -s", 1)]
    [InlineData("-no-encoding", 1)]
    [InlineData("-ignore-case -encoding shift-jis -case-sensitive", 1)]
    [InlineData("-glob *i* -no-encoding", 1)]
    public async Task Rg_DoesNotInterpretEncodingNamesAsCaseOptions(string options, int status)
    {
        var host = new MockFileSystem();
        host.AddFile("/input", "hit\n");
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", [.. options.Split(' '), "HIT", "/input"])));

        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(status == 0 ? "/input:hit\n" : "", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-Enot-an-encoding")]
    [InlineData("--encoding=not-an-encoding --no-encoding")]
    public async Task Rg_RejectsUnknownEncodingsBeforeOpeningInputs(string options)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsAssignableFrom<IShellTool>(SearchTestTools.ParseRg(BuildInvocation("rg",
            [.. options.Split(' '), "hit", "/missing"])));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains("unknown encoding 'not-an-encoding'", host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.ReadCallCount);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("utf-8")]
    [InlineData("utf-16le")]
    [InlineData("utf-16be")]
    public async Task Rg_HandlesSplitBomsAndCharactersOnStandardInput(string encodingName)
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = 1 };
        host.SetStandardInputBytes(EncodeSearchInput(encodingName, true, "skip\r\n😀 café\r\n"));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-n", "café", "-")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("2:😀 café\r\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("utf-32le", "utf-32", true)]
    [InlineData("utf-32be", "utf-32", true)]
    [InlineData("utf-32le", "utf-32be", true)]
    [InlineData("utf-32be", "utf-32be", true)]
    [InlineData("utf-32le", "utf-32", false)]
    [InlineData("utf-32be", "utf-32be", false)]
    public async Task Rg_UsesUtf32ByteOrderMarksWithAnExplicitUtf32Codec(string source, string selected, bool bom)
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = 1 };
        host.SetStandardInputBytes(EncodeSearchInput(source, bom, "😀 café\r\n"));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-E" + selected, "café", "-")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("😀 café\r\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("EF0A", "ï")]
    [InlineData("EFBB0A", "ï»")]
    [InlineData("FE0A", "þ")]
    public async Task Rg_ReturnsACompleteLineWhenTheOpenPipePrefixCannotBeABom(string input, string pattern)
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var host = new BasicShellHost(TreeSource.Empty(), StandardShellTools.Registry, new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        var pipe = Assert.IsType<PipeDescriptors>((await host.CreatePipeAsync(lifetimeToken: cancellation.Token, cancellation.Token)).Descriptors);
        await host.WriteAsync(pipe.Write, Convert.FromHexString(input), cancellation.Token);
        var invocation = new CommandInvocation("rg",
            new[] { "-Ewindows-1252", "-m1", pattern, "-" }.Select(ShellValue.FromText).ToArray(),
            ShellPath.Root, [], pipe.Read, null, null);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(invocation));
        try
        {
            Assert.Equal(0, await tool.ExecuteAsync(host, cancellation.Token));
            Assert.Equal(pattern + "\n", host.StandardOutput.TextContent);
            Assert.Empty(host.StandardError.TextContent);
        }
        finally
        {
            await host.CloseDescriptorAsync(pipe.Write);
            await host.CloseDescriptorAsync(pipe.Read);
        }
    }

    [Theory]
    [InlineData("-n", "2:café café\r\n")]
    [InlineData("-co", "2\n")]
    [InlineData("-c", "1\n")]
    [InlineData("-q", "")]
    [InlineData("-l", "<stdin>\n")]
    [InlineData("-o", "café\ncafé\n")]
    [InlineData("-Uo", "café\ncafé\n")]
    [InlineData("-C1", "before\r\ncafé café\r\nafter\n")]
    public async Task Rg_PreservesOutputModesAfterDecoding(string mode, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes(EncodeSearchInput("utf-16be", true, "before\r\ncafé café\r\nafter\n"));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", mode, "café", "-")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_JsonOutputContainsDecodedText()
    {
        var host = new MockFileSystem();
        host.AddFile("/input", EncodeSearchInput("utf-16le", true, "café\r\n"));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--json", "café", "/input")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        using var json = JsonDocument.Parse(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("/input", json.RootElement.GetProperty("path").GetString());
        Assert.Equal("café\r\n", json.RootElement.GetProperty("line").GetString());
        Assert.Equal(1, json.RootElement.GetProperty("line_number").GetInt32());
    }

    [Fact]
    public async Task Rg_DetectsEachFilesBomIndependently()
    {
        await using var host = new RgTestHost(TreeSource.Source(
            TreeSource.File("a", EncodeSearchInput("utf-16le", true, "café\n")),
            TreeSource.File("b", EncodeSearchInput("utf-16be", true, "café\n")),
            TreeSource.File("c", "café\n")));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-c", "café", "/a", "/b", "/c")));

        Assert.Equal(0, await tool.ExecuteAsync(host.Host, CancellationToken.None));
        Assert.Equal("/a:1\n/b:1\n/c:1\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("FF", "�")]
    [InlineData("00D8", "�")]
    [InlineData("41000A0042", "A\n�")]
    public async Task Rg_ReplacesMalformedOrTruncatedUtf16(string input, string expected)
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = 1 };
        host.SetStandardInputBytes(Convert.FromHexString(input));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-Eutf-16le", "-U", ".", "-")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected + "\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("", "hit\n")]
    [InlineData("-Enone", "\uFEFFhit\n")]
    public async Task Rg_RawModePreservesUtf8BomBytes(string option, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes(EncodeSearchInput("utf-8", true, "hit\n"));
        var arguments = option.Length == 0 ? new[] { "hit", "-" } : [option, "hit", "-"];
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", arguments)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rg_SearchesBufferedAndStreamingEncodedFiles(bool buffered)
    {
        var host = new MockFileSystem { PreparedReadsAreBuffered = buffered };
        host.AddFile("/input", EncodeSearchInput("utf-16le", true, "café\n" + new string('x', 600_000)));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-m1", "café", "/input")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("/input:café\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Rg_ClosesTheEncodedSourceAfterCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var reads = 0;
        var host = new MockFileSystem
        {
            PreparedReadsAreBuffered = false,
            PreparedReadSizeKnown = false,
            BeforeDescriptorRead = descriptor =>
            {
                if (descriptor != FileDescriptor.StdIn && ++reads == 2)
                    cancellation.Cancel();
            }
        };
        host.AddFile("/input", EncodeSearchInput("utf-16le", true, "café\n"));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "café", "/input")));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, cancellation.Token));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData(64 * 1024, 2)]
    [InlineData(4 * 1024 * 1024, 1)]
    public async Task Rg_DecoderWorkspaceSharesAllowanceAndReleasesIt(int allowance, int expectedStatus)
    {
        var governor = new MemoryGovernor(allowance);
        var host = new MockFileSystem { MemoryBudget = governor };
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(new CommandInvocation("rg",
            [ShellValue.FromText("absent"), ShellValue.FromText("-")], ShellPath.Root, [],
            stdIn: null, stdOut: FileDescriptor.DevNull, stdErr: FileDescriptor.DevNull)));
        for (var iteration = 0; iteration < 3; iteration++)
        {
            host.SetStandardInputBytes(EncodeSearchInput("utf-16le", true, "hit\n"));
            Assert.Equal(expectedStatus, await tool.ExecuteAsync(host, CancellationToken.None));
            Assert.Equal(0, governor.ReservedBytes);
        }
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 2)]
    public async Task Rg_AccountsForDecodedExpansion(bool expanded, int expectedStatus)
    {
        const int DecoderWorkspaceBytes = 1024 * 1024;
        const int FramingBufferBytes = 64 * 1024;
        const int AvailableLineBytes = 7 * 1024;
        var host = new MockFileSystem
        {
            MemoryBudget = new MemoryGovernor(DecoderWorkspaceBytes + FramingBufferBytes + AvailableLineBytes)
        };
        host.SetStandardInputBytes(Enumerable.Repeat(expanded ? (byte)0xe9 : (byte)'x', 1024).ToArray());
        // Allow the decoder, pattern and ASCII line, but not its two-byte UTF-8 expansion.
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-Ewindows-1252", "absent", "-")));

        Assert.Equal(expectedStatus, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        if (expanded)
            Assert.Contains("memory budget", host.GetOutput(FileDescriptor.StdErr));
        else
            Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    private static byte[] EncodeSearchInput(string name, bool bom, string text)
    {
        var encoding = name switch
        {
            "utf-8" => Encoding.UTF8,
            "utf-16le" => Encoding.Unicode,
            "utf-16be" => Encoding.BigEndianUnicode,
            "utf-32le" => Encoding.UTF32,
            "utf-32be" => new UTF32Encoding(bigEndian: true, byteOrderMark: true),
            _ => CodePagesEncodingProvider.Instance.GetEncoding(name) ?? throw new ArgumentException(name)
        };
        return bom ? [.. encoding.GetPreamble(), .. encoding.GetBytes(text)] : encoding.GetBytes(text);
    }
}
