using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed class CutTests
{
    [Theory]
    [InlineData("-d: -f1- --complement", "a:b\nc\n", "\n\n")]
    [InlineData("-d: -f1- --complement", "a\nb:c\nd", "\n\n")]
    [InlineData("-d: -f1- --complement", "a:b", "")]
    [InlineData("-d: -f1- --complement", "a", "")]
    [InlineData("-d: -f1- --complement", "a\nb", "a\nb\n")]
    [InlineData("-d: -f1- --complement", "\na\n\n", "\na\n\n")]
    [InlineData("-d: -f1- --complement -s", "a:b\nc\n", "")]
    [InlineData("-d: -f1- --complement -z", "a:b\0c\0", "\0\0")]
    [InlineData("-dé -f1- --complement", "aéb\nc\n", "\n\n")]
    [InlineData("-wf1- --complement", "a b\nc\n", "\nc\n")]
    [InlineData("-d: -f1 --complement", "a:b\nc", "b\nc\n")]
    [InlineData("-d: -f2- --complement", "a:b\nc", "a\nc\n")]
    [InlineData("-b1- --complement", "a:b\nc", "\n\n")]
    public async Task EmptyFieldSelectionPreservesOnlyActualSeparators(string options, string input, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput(input);
        var tool = Cut.Parse(BuildInvocation("cut", options.Split(' ')));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task EmptySelectionUsesBoundedBlocksEvenAcrossShortFileReads()
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = 3071 };
        var first = new string('a', 256 * 1024 - 1) + "\n";
        host.AddFile("/input", first + "x:y\nplain\n");
        var tool = Cut.Parse(BuildInvocation("cut", "-d:", "-f1-", "--complement", "input"));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(first + "\n\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-f2,3,5-", "b|c|e|\n\n|\n")]
    [InlineData("-f2,3,5- --complement", "a|d\nx\n1|4\n")]
    [InlineData("-f1- --complement", "\n\n")]
    public async Task FieldRangesResetForDifferentRowWidths(string options, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("a,b,c,d,e,\nx,\n1,,,4");
        var tool = Assert.IsType<Cut>(Cut.Parse(BuildInvocation("cut", [.. options.Split(' '), "-d,", "-O|"])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-nb1", "0A")]
    [InlineData("--no-partial -b2", "C3A90A")]
    [InlineData("-nn -b1,3 -O_", "780A")]
    [InlineData("-nb1,2 -O_", "C3A90A")]
    [InlineData("-nb2,3 -O_ -O+", "C3A92B780A")]
    [InlineData("-nb1 --complement", "C3A9780A")]
    [InlineData("-nb2 --complement", "780A")]
    [InlineData("-b1", "C30A")]
    [InlineData("-nc1", "C3A90A")]
    public async Task Cut_ByteSelectionsCanRequireCompleteCharacters(string options, string hex)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("éx\n");
        var tool = Assert.IsType<Cut>(Cut.Parse(BuildInvocation("cut", options.Split(' '))));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(Convert.FromHexString(hex), host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-nb1,3", "漢", "")]
    [InlineData("-nb2 --complement", "漢", "")]
    [InlineData("-nb3", "漢", "漢")]
    [InlineData("-nb1-2,3", "aé", "aé")]
    [InlineData("-nb1,3", "aé", "a:é")]
    [InlineData("-nb1-2,4-", "a漢b", "ab")]
    [InlineData("-nb1,2,3,4,5", "a🍇", "a:🍇")]
    [InlineData("-nb1-2,3-4,5-", "a漢b", "a漢:b")]
    public async Task Cut_NoPartialUsesContinuousCoverageWithinCharacters(string flags, string text, string expected)
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = 1 };
        host.SetStandardInput(text + "\n");
        var tool = Assert.IsType<Cut>(Cut.Parse(BuildInvocation("cut", [..flags.Split(' '), "-O:"])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected + "\n", host.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Cut_NoPartialPreservesInvalidBytesAndResetsAtNul()
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes([0xf0, 0x9f, 65, 0, 0xc3, 0xa9, 0, 0xff, 0x80]);
        var tool = Assert.IsType<Cut>(Cut.Parse(BuildInvocation("cut", "-znb2")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(new byte[] { 0x9f, 0, 0xc3, 0xa9, 0, 0x80, 0 }, host.GetOutputBytes(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Cut_NoPartialHandlesACharacterSpanningReadBuffers()
    {
        var host = new MockFileSystem();
        host.SetStandardInput(new string('x', 65535) + "🙂a\n");
        var tool = Assert.IsType<Cut>(Cut.Parse(BuildInvocation("cut", "-nb65536,65539-65540", "-O_")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("a\n", host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-F1,2", " a\n")]
    [InlineData("-F1- -O,", ",a,b,c,\n")]
    [InlineData("-O, -F1-", ",a,b,c,\n")]
    [InlineData("-w -w -f1,2", "\ta\n")]
    [InlineData("--whitespace-delimited -f1,2", "\ta\n")]
    [InlineData("--whitespace-delimited=trimmed -f1,2", "a\tb\n")]
    [InlineData("--whitespace-delimited=trimmed -wf1,2", "\ta\n")]
    [InlineData("-w --whitespace-delimited=trimmed -F1,2", "a b\n")]
    [InlineData("-wf1,2 --complement -O_", "b_c_\n")]
    public async Task Cut_BlankRunsRespectEdgeModeAndExplicitOutput(string options, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("  a  \tb\u2002 c \t\n");
        var tool = Assert.IsType<Cut>(Cut.Parse(BuildInvocation("cut", options.Split(' '))));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-d: -F1,2", "a b\n")]
    [InlineData("-F1,2 -d:", "a b\n")]
    [InlineData("-f1,2 -d: -O, -O+", "a+b\n")]
    public async Task Cut_ExplicitDelimitersOverrideFieldDefaults(string options, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("a:b:c\n");
        var tool = Assert.IsType<Cut>(Cut.Parse(BuildInvocation("cut", options.Split(' '))));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Cut_OnlyDelimitedAppliesAfterTrimmingAndLeavesNonblankBytesAlone()
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes([.. "  a  \0 \0a\u00a0b\0a\nb\0  x "u8, 0xff, 9, 0]);
        var tool = Assert.IsType<Cut>(Cut.Parse(BuildInvocation("cut", "-zsf2", "--whitespace-delimited=trimmed")));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(new byte[] { 0xff, 0 }, host.GetOutputBytes(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-F1 -F2")]
    [InlineData("-F1 -f1")]
    [InlineData("-w -d: -f1")]
    [InlineData("-wc1")]
    [InlineData("--whitespace-delimited=bad -w -f1")]
    public async Task Cut_InvalidBlankModesFailBeforeReading(string options)
    {
        var host = new MockFileSystem();
        var error = Assert.IsType<Error>(Cut.Parse(BuildInvocation("cut", options.Split(' '))));
        Assert.Equal(1, await error.ExecuteAsync(host, CancellationToken.None));
        Assert.NotEmpty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.ReadCallCount);
    }

    [Fact]
    public async Task Cut_PreservesOpenErrorDetails()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddReadOpenError("/blocked.tsv", "Access denied.\n");

        var tool = Assert.IsType<Cut>(Cut.Parse(BuildInvocation("cut", "-f1", "/blocked.tsv")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal("cut: /blocked.tsv: Access denied.\n", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Cut_SelectsDefaultTabFields()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/data.tsv", "alpha\tbravo\none\ttwo\n");

        var tool = Assert.IsType<Cut>(Cut.Parse(BuildInvocation("cut", "-f1", "/data.tsv")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("alpha\none\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Cut_SelectsCustomDelimitedFields()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/data.csv", "a,b,c\n1,2,3\n");

        var tool = Assert.IsType<Cut>(Cut.Parse(BuildInvocation("cut", "-d,", "-f1,3", "/data.csv")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("a,c\n1,3\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Cut_SelectsCharacterRange()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/data.txt", "abcdefghi\nshort\n");

        var tool = Assert.IsType<Cut>(Cut.Parse(BuildInvocation("cut", "-c1-8", "/data.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("abcdefgh\nshort\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Cut_ReadsStandardInputWhenNoFilesAreProvided()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("x,y,z\n");

        var tool = Assert.IsType<Cut>(Cut.Parse(BuildInvocation("cut", "-d,", "-f2")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("y\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Cut_ReadsDashAsStandardInput()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("x:y:z\n");

        var tool = Assert.IsType<Cut>(Cut.Parse(BuildInvocation("cut", "-d:", "-f3", "-")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("z\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Cut_ReturnsErrorForMissingFiles()
    {
        var fileSystem = new MockFileSystem();

        var tool = Assert.IsType<Cut>(Cut.Parse(BuildInvocation("cut", "-f1", "/missing.tsv")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal("cut: /missing.tsv: No such file or directory\n", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Cut_ReturnsErrorForMalformedFieldList()
    {
        var fileSystem = new MockFileSystem();

        var tool = Cut.Parse(BuildInvocation("cut", "-f0"));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal("cut: invalid field list '0'\n", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-f1 -c1")]
    [InlineData("-b1 -b2")]
    [InlineData("-c1 --characters=1")]
    [InlineData("--fields=1 -f 1")]
    [InlineData("-d:: -d: -f2")]
    public async Task InvalidEarlierSelectionOrDelimiterFailsBeforeInput(string arguments)
    {
        var host = new MockFileSystem();
        var tool = Cut.Parse(BuildInvocation("cut", [..arguments.Split(' '), "/missing"]));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.DoesNotContain("/missing", host.GetOutput(FileDescriptor.StdErr));
        Assert.Contains(arguments.StartsWith("-d", StringComparison.Ordinal) ? "single character" : "only one type",
            host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-b2-", "x", "\n")]
    [InlineData("-zb1", "x", "x\0")]
    [InlineData("-zb1", "", "")]
    [InlineData("-sf2", "x", "")]
    [InlineData("-f2 -d: -d,", "a:b,c", "c\n")]
    [InlineData("-f2 --delimiter=", "a\0b", "b\n")]
    [InlineData("-f1,2 -d, --output-delimiter=", "a,b", "a\0b\n")]
    public async Task FinalRecordUsesItsSelectedTerminator(string options, string input, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput(input);
        var tool = Cut.Parse(BuildInvocation("cut", options.Split(' ')));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Cut_SuppressesUndelimitedLines()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/data.csv", "plain\na,b\n");

        var tool = Assert.IsType<Cut>(Cut.Parse(BuildInvocation("cut", "-s", "-d,", "-f1", "/data.csv")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("a\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Cut_PassesUndelimitedFieldLinesThroughByDefault()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/data.csv", "plain\na,b\n");

        var tool = Assert.IsType<Cut>(Cut.Parse(BuildInvocation("cut", "-d,", "-f2", "/data.csv")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("plain\nb\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Cut_SupportsByteModeComplementAndOutputDelimiter()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/data.txt", "abcdef\n");

        var tool = Assert.IsType<Cut>(Cut.Parse(
            BuildInvocation("cut", "-b2-3,5-", "--complement", "--output-delimiter=:", "/data.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("a:d\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Cut_InsertsOutputDelimiterBetweenAdjacentCharacterSelections()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/data.txt", "abc\n");

        var tool = Assert.IsType<Cut>(Cut.Parse(
            BuildInvocation("cut", "-c1,2", "--output-delimiter=:", "/data.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("a:b\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Cut_SupportsZeroTerminatedRecords()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInputBytes("a,b\0c,d\0"u8.ToArray());

        var tool = Assert.IsType<Cut>(Cut.Parse(BuildInvocation("cut", "-z", "-d,", "-f2")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("b\0d\0"u8.ToArray(), fileSystem.GetOutputBytes(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Cut_SupportsClusteredShortOptionsBeforeValueOption()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/data.csv", "plain\na,b\n");

        var tool = Assert.IsType<Cut>(Cut.Parse(BuildInvocation("cut", "-sd,", "-f1", "/data.csv")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("a\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Cut_AcceptsDashPrefixedRangeValues()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/data.csv", "a,b,c\n1,2,3\n");

        var tool = Assert.IsType<Cut>(Cut.Parse(BuildInvocation("cut", "-d,", "-f", "-2", "/data.csv")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("a,b\n1,2\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Cut_LongOptionsWork()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/data.csv", "a,b,c\n");

        var tool = Assert.IsType<Cut>(Cut.Parse(BuildInvocation(
            "cut",
            "--delimiter=,",
            "--fields",
            "1,3",
            "--output-delimiter=:",
            "/data.csv")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("a:c\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("2,4", false, "aé😀界z\n", "é|界\n")]
    [InlineData("2,4", true, "aé😀界z\n", "a|😀|z\n")]
    [InlineData("2,3", false, "aé😀界z", "é|😀\n")]
    [InlineData("2-3,3-4", false, "aé😀界z\n", "é😀界\n")]
    [InlineData("2-2147483647", true, "aé😀界z\n", "a\n")]
    [InlineData("1-2147483647", true, "aé😀界z\n", "\n")]
    [InlineData("9", false, "é\n", "\n")]
    [InlineData("1", false, "\ré\n", "\r\n")]
    public async Task Cut_CharacterScanPreservesRangesAndUtf8(
        string ranges, bool complement, string input, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput(input);
        var arguments = new List<string> { "-c" + ranges, "--output-delimiter=|" };
        if (complement)
            arguments.Add("--complement");
        var tool = Assert.IsType<Cut>(Cut.TryParse(new CommandInvocation("cut", arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("1,3-5", false, "||b|")]
    [InlineData("2,4", true, "||")]
    [InlineData("1,2", false, "|a")]
    [InlineData("9", false, "")]
    [InlineData("1-2147483647", true, "")]
    public async Task Cut_FieldScanPreservesEmptyFieldsAndMultibyteDelimiters(
        string ranges, bool complement, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("éaéébé");
        var arguments = new List<string> { "-f" + ranges, "-dé", "--output-delimiter=|" };
        if (complement)
            arguments.Add("--complement");
        var tool = Assert.IsType<Cut>(Cut.TryParse(new CommandInvocation("cut", arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected + "\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Cut_CharacterScanPreservesInvalidUtf8AsIndividualBytes()
    {
        var host = new MockFileSystem();
        host.SetStandardInputBytes([0xc3, 0x28, 0xf0, 0x9f, (byte)'\n']);
        var tool = Assert.IsType<Cut>(Cut.TryParse(BuildInvocation("cut", "-c1,3-4", "--output-delimiter=|")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(new byte[] { 0xc3, (byte)'|', 0xf0, 0x9f, (byte)'\n' }, host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }
}
