using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Lokad.ContentAddr.Memory;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed class NlTests
{
    [Theory]
    [InlineData("-v-3", "-i1", "-00003\ta\n-00002\tb\n")]
    [InlineData("-v0", "-i-1", "000000\ta\n-00001\tb\n")]
    [InlineData("-v2147483647", "-i1", "2147483647\ta\n2147483648\tb\n")]
    [InlineData("-v-2147483648", "-i-1", "-2147483648\ta\n-2147483649\tb\n")]
    public async Task ZeroPaddingFollowsTheSignAndCountersDoNotWrap(string start, string step, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("a\nb\n");
        var tool = Assert.IsType<Nl>(Nl.TryParse(BuildInvocation("nl", "-nrz", start, step)));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Nl_DefaultNumbersOnlyNonEmptyBodyLines()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "alpha\n\nbeta\n");

        var tool = Assert.IsType<Nl>(Nl.TryParse(BuildInvocation("nl", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("     1\talpha\n       \n     2\tbeta\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Nl_BodyNumberingAllNumbersBlankLines()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "alpha\n\nbeta\n");

        var tool = Assert.IsType<Nl>(Nl.TryParse(BuildInvocation("nl", "-b", "a", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("     1\talpha\n     2\t\n     3\tbeta\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Nl_BodyNumberingAllNumbersBlankLines_CombinedFlag()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "alpha\n\nbeta\n");

        var tool = Assert.IsType<Nl>(Nl.TryParse(BuildInvocation("nl", "-ba", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("     1\talpha\n     2\t\n     3\tbeta\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Nl_BodyNumberingTNumbersOnlyNonEmptyLines()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "alpha\n\nbeta\n");

        var tool = Assert.IsType<Nl>(Nl.TryParse(BuildInvocation("nl", "-b", "t", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("     1\talpha\n       \n     2\tbeta\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Nl_BodyNumberingNDisablesBodyNumbers()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "alpha\n\nbeta\n");

        var tool = Assert.IsType<Nl>(Nl.TryParse(BuildInvocation("nl", "-b", "n", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("       alpha\n       \n       beta\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Nl_BodyNumberingPatternMatchesOnlySelectedLines()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "alpha\nmatch here\nbeta\n");

        var tool = Assert.IsType<Nl>(Nl.TryParse(BuildInvocation("nl", "-b", "pmatch", "/file.txt"), Examples.PcreNetUnixRegexEngine.Instance));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("       alpha\n     1\tmatch here\n       beta\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData(@"p^\(.\)\1$", "aa\nab\néé\ncc\r\n", "     1\taa\n       ab\n     2\téé\n       cc\r\n")]
    [InlineData("p^a+$", "a+\naa\n", "     1\ta+\n       aa\n")]
    [InlineData(@"p^a\+$", "aa\na+\n", "     1\taa\n       a+\n")]
    public async Task Nl_PatternsPreserveBreAndLfSemantics(string style, string input, string expected)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput(input);
        var tool = Assert.IsType<Nl>(Nl.TryParse(BuildInvocation("nl", "-b", style), Examples.PcreNetUnixRegexEngine.Instance));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));

        Assert.Equal(expected, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Nl_UsesEachSectionsPattern()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("\\:\\:\\:\nhead\nbody\n\\:\\:\nhead\nbody\n\\:\nfoot\nbody\n");
        var tool = Assert.IsType<Nl>(Nl.TryParse(BuildInvocation("nl", "-p", "-hphead", "-bpbody", "-fpfoot"), Examples.PcreNetUnixRegexEngine.Instance));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));

        Assert.Equal("\n     1\thead\n       body\n\n       head\n     2\tbody\n\n     3\tfoot\n       body\n",
            fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-w0 --number-width=1", "number width")]
    [InlineData("-nBAD -nrz", "number format")]
    [InlineData("-bX -ba", "body numbering")]
    [InlineData("--header-numbering=X -ha", "header numbering")]
    [InlineData("-fX -fa", "footer numbering")]
    [InlineData("-l-1 -l1", "blank line count")]
    [InlineData("-bp[ -ba", "invalid regular expression")]
    [InlineData("-hp[ --number-width=0", "invalid regular expression")]
    [InlineData("-w0 -bp[", "number width")]
    [InlineData("-fa -fp[", "invalid regular expression")]
    public async Task InvalidEarlierOptionCannotBeOverridden(string options, string diagnostic)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsAssignableFrom<IShellTool>(Nl.TryParse(
            BuildInvocation("nl", [..options.Split(' '), "missing"]), Examples.PcreNetUnixRegexEngine.Instance));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Contains(diagnostic, host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.ResolutionBatches);
    }

    [Theory]
    [InlineData("-bpfoo -ba -l0", "1\ta\n2\t\n")]
    [InlineData("-ba --body-numbering=p^$", "  a\n1\t\n")]
    [InlineData("-bpa -bpb -bpa", "1\ta\n  \n")]
    [InlineData("-w2 -nrz --number-width=1", "1\ta\n  \n")]
    public async Task LastValidStyleAppliesAndReleasesSupersededMatchers(string options, string output)
    {
        var budget = new MemoryGovernor(Examples.PcreNetUnixRegexEngine.WorkspaceBytes + 256 * 1024);
        var host = new MockFileSystem { MemoryBudget = budget };
        host.SetStandardInput("a\n\n");
        var tool = Assert.IsType<Nl>(Nl.TryParse(BuildInvocation("nl", ["-w1", ..options.Split(' ')]),
            Examples.PcreNetUnixRegexEngine.Instance));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public async Task Nl_InvalidPatternReleasesPreviouslyCompiledMatchers()
    {
        const long AllowanceBytes = 4 * 1024 * 1024;
        var governor = new MemoryGovernor(AllowanceBytes);
        var fileSystem = new MockFileSystem { MemoryBudget = governor };
        fileSystem.SetStandardInput("a\n");
        var tool = Assert.IsType<Nl>(Nl.TryParse(BuildInvocation("nl", "-bpa", "-hp["), Examples.PcreNetUnixRegexEngine.Instance));

        Assert.Equal(1, await tool.ExecuteAsync(fileSystem, CancellationToken.None));

        Assert.Contains("invalid regular expression", fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, governor.ReservedBytes);
    }

    [Fact]
    public async Task Nl_HeaderNumberingCanBeEnabledPerLogicalPage()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "before\n\\:\\:\\:\nhead\n\\:\\:\nbody\n\\:\nfoot\n");

        var tool = Assert.IsType<Nl>(Nl.TryParse(BuildInvocation("nl", "-h", "aa", "-b", "t", "-f", "n", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("     1\tbefore\n\n     1\thead\n\n     1\tbody\n\n       foot\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Nl_FooterNumberingCanBeEnabledPerLogicalPage()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "before\n\\:\\:\\:\nhead\n\\:\\:\nbody\n\\:\nfoot\n");

        var tool = Assert.IsType<Nl>(Nl.TryParse(BuildInvocation("nl", "-h", "n", "-b", "t", "-f", "aa", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("     1\tbefore\n\n       head\n\n     1\tbody\n\n     1\tfoot\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Nl_CustomSectionDelimiterChangesLogicalPageParsing()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "before\nababa\nhead\nabab\nbody\nab\nfoot\n");

        var tool = Assert.IsType<Nl>(Nl.TryParse(BuildInvocation("nl", "-d", "ab", "-h", "aa", "-b", "aa", "-f", "aa", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("     1\tbefore\n     2\tababa\n     3\thead\n\n     1\tbody\n\n     1\tfoot\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Nl_LineIncrementAdvancesNumbering()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "alpha\nbeta\n");

        var tool = Assert.IsType<Nl>(Nl.TryParse(BuildInvocation("nl", "-i", "3", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("     1\talpha\n     4\tbeta\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Nl_JoinBlankLinesNumbersOnlyLastLineOfGroup()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\n\n\n\nb\n");

        var tool = Assert.IsType<Nl>(Nl.TryParse(BuildInvocation("nl", "-b", "a", "-l", "2", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("     1\ta\n       \n     2\t\n       \n     3\tb\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Nl_NumberFormatLnIsLeftJustified()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "alpha\nbeta\n");

        var tool = Assert.IsType<Nl>(Nl.TryParse(BuildInvocation("nl", "-n", "ln", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("1     \talpha\n2     \tbeta\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Nl_NumberFormatRnIsRightJustified()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "alpha\nbeta\n");

        var tool = Assert.IsType<Nl>(Nl.TryParse(BuildInvocation("nl", "-n", "rn", "-w", "4", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("   1\talpha\n   2\tbeta\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Nl_NumberFormatRzUsesLeadingZeros()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "alpha\nbeta\n");

        var tool = Assert.IsType<Nl>(Nl.TryParse(BuildInvocation("nl", "-n", "rz", "-w", "4", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("0001\talpha\n0002\tbeta\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Nl_NoRenumberKeepsCountingAcrossLogicalPages()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "before\n\\:\\:\\:\nhead\n\\:\\:\nbody\n\\:\nfoot\n");

        var tool = Assert.IsType<Nl>(Nl.TryParse(BuildInvocation("nl", "-h", "aa", "-b", "aa", "-f", "aa", "-p", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("     1\tbefore\n\n     2\thead\n\n     3\tbody\n\n     4\tfoot\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Nl_NumberSeparatorCanBeCustomized()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "alpha\nbeta\n");

        var tool = Assert.IsType<Nl>(Nl.TryParse(BuildInvocation("nl", "-s", " | ", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("     1 | alpha\n     2 | beta\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Nl_StartingLineNumberCanBeChanged()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "alpha\nbeta\n");

        var tool = Assert.IsType<Nl>(Nl.TryParse(BuildInvocation("nl", "-v", "3", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("     3\talpha\n     4\tbeta\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Nl_NumberWidthCanBeChanged()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "alpha\nbeta\n");

        var tool = Assert.IsType<Nl>(Nl.TryParse(BuildInvocation("nl", "-w", "4", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("   1\talpha\n   2\tbeta\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    public async Task Nl_RejectsInvalidNumberWidthBeforeReadingInput(string width)
    {
        var fileSystem = new MockFileSystem();
        var tool = Assert.IsType<Error>(Nl.TryParse(BuildInvocation("nl", "--number-width=" + width)));

        Assert.Equal(1, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Equal("nl: number width must be positive\n", fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Nl_AcceptsLargeNumberWidth()
    {
        const int NumberWidth = 2 * 1024 * 1024;
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("a\n");
        var tool = Assert.IsType<Nl>(Nl.TryParse(BuildInvocation("nl", "-w", NumberWidth.ToString(CultureInfo.InvariantCulture))));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        var output = fileSystem.GetOutput(FileDescriptor.StdOut);
        Assert.Equal(NumberWidth + "\ta\n".Length, output.Length);
        Assert.EndsWith(" 1\ta\n", output);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Nl_NumberWidthUsesSharedAllowance(bool sufficientMemory)
    {
        const int NumberWidth = 2 * 1024 * 1024;
        const long AcceptedBudgetBytes = 8 * 1024 * 1024;
        const long RefusedBudgetBytes = 1024 * 1024;
        var governor = new MemoryGovernor(sufficientMemory ? AcceptedBudgetBytes : RefusedBudgetBytes);
        await using var host = new BasicShellHost(TreeSource.Source(TreeSource.File("input", "a\n")),
            StandardShellTools.Registry, new MemoryStore(), ShellCaptureLimits.Standard, governor);
        await host.FileTree.ListDirectoryAsync("/", CancellationToken.None);
        var baseline = governor.ReservedBytes;

        var result = await host.RunAsync($"nl -w {NumberWidth} /input >/dev/null", CancellationToken.None);

        Assert.Equal(sufficientMemory ? 0 : 1, result.ExitCode);
        Assert.Equal(baseline, governor.ReservedBytes);
        if (sufficientMemory)
            Assert.Empty(host.StandardError.TextContent);
        else
            Assert.Contains("shared memory budget exhausted", host.StandardError.TextContent);
        Assert.Equal(0, (await host.RunAsync("true", CancellationToken.None)).ExitCode);
    }

    [Fact]
    public async Task Nl_RejectsUnrepresentableOutputLine()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("a\n");
        var tool = Assert.IsType<Nl>(Nl.TryParse(BuildInvocation("nl", "-w", int.MaxValue.ToString(CultureInfo.InvariantCulture))));

        Assert.Equal(1, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Equal("nl: output line exceeds the CLR array length limit\n", fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Nl_CombinedFormattingOptionsCompose()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "alpha\nbeta\n");

        var tool = Assert.IsType<Nl>(Nl.TryParse(BuildInvocation("nl", "-v", "10", "-i", "5", "-n", "rz", "-w", "4", "-s", " | ", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("0010 | alpha\n0015 | beta\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Nl_ReadsStandardInputWhenNoFileIsProvided()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("alpha\nbeta\n");

        var tool = Assert.IsType<Nl>(Nl.TryParse(BuildInvocation("nl")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("     1\talpha\n     2\tbeta\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Nl_TerminatesAnUnterminatedInputRecord()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("alpha");

        var tool = Assert.IsType<Nl>(Nl.TryParse(BuildInvocation("nl")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("     1\talpha\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Nl_DashUsesStandardInput()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("alpha\nbeta\n");

        var tool = Assert.IsType<Nl>(Nl.TryParse(BuildInvocation("nl", "-")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("     1\talpha\n     2\tbeta\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }
}
