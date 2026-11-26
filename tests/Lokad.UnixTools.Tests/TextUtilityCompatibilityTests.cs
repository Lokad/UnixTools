using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

[CollectionDefinition(nameof(TextUtilityCompatibilityCollection), DisableParallelization = true)]
public sealed class TextUtilityCompatibilityCollection
{
}

[Collection(nameof(TextUtilityCompatibilityCollection))]
public sealed class TextUtilityCompatibilityTests
{

    [Fact]
    public async Task Sed_InsertWritesBeforeTheAddressedLine()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("one\ntwo\nthree\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "2i inserted")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("one\ninserted\ntwo\nthree\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("i inserted\\n", "inserted\n\none\n")]
    [InlineData("a inserted\\n", "one\ninserted\n\n")]
    [InlineData("c inserted\\n", "inserted\n\n")]
    public async Task Sed_TextCommandsKeepSemanticLfSeparateFromTheirOutputTerminator(
        string script,
        string expected)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("one\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", script)));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(expected, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_AppendSeparatesItsTextFromAnUnterminatedPatternSpace()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("one");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "a inserted")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("one\ninserted\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_SeparatesUnterminatedRecordsAcrossInputFiles()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/first.txt", "one");
        fileSystem.AddFile("/second.txt", "two");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation(
            "sed",
            "s/o/O/",
            "/first.txt",
            "/second.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("One\ntwO", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_QuitTerminatesItsAutomaticOutput()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("one");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "q")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("one\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_InsertAcceptsPosixNextLineText()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("one\ntwo\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "2i\\\ninserted")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("one\ninserted\ntwo\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_InsertAcceptsEmptyPosixText()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("one\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "i\\")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("one\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("i\\\n", "\none\n")]
    [InlineData("a\\\n", "one\n\n")]
    [InlineData("c\\\n", "\n")]
    public async Task Sed_PosixTextCommandsPreserveAnExplicitEmptyLine(
        string script,
        string expected)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("one\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", script)));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(expected, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("a")]
    [InlineData("c")]
    [InlineData("i")]
    public async Task Sed_BareTextCommandsAreRejected(string script)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("one\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", script)));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.NotEqual(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("1i\\\nfirst\\\nsecond", "first\nsecond\ninput\n")]
    [InlineData("1a\\\nfirst\\\nsecond", "input\nfirst\nsecond\n")]
    [InlineData("1c\\\nfirst\\\nsecond", "first\nsecond\n")]
    public async Task Sed_TextCommandsAcceptMultiplePosixTextLines(string script, string expected)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("input\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", script)));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(expected, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_InsertPreservesTrailingWhitespaceInText()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("one\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "1i inserted  ")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("inserted  \none\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_InsertComposesWithInPlaceEditing()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "one\ntwo\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-i", "2i inserted", "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("one\ninserted\ntwo\n", fileSystem.ReadFile("/file.txt"));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_InPlaceStreamsThroughAnUnusedTemporaryFile()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", string.Concat(Enumerable.Repeat("input\n", 16_384)));
        fileSystem.AddFile("/file.txt.sed-tmp", "preserve\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation(
            "sed",
            "-i",
            "s/input/output/",
            "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        var expected = string.Concat(Enumerable.Repeat("output\n", 16_384));
        Assert.Equal(expected, fileSystem.ReadFile("/file.txt"));
        Assert.Equal("preserve\n", fileSystem.ReadFile("/file.txt.sed-tmp"));
        Assert.False(fileSystem.FileExists("/file.txt.sed-tmp.1"));
        Assert.True(fileSystem.MaximumOpenFileAppendLength < expected.Length);
    }

    [Fact]
    public async Task Sed_InPlaceBackupSuffixCannotAliasTheTemporaryFile()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "input\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation(
            "sed",
            "-i.sed-tmp",
            "s/input/output/",
            "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("output\n", fileSystem.ReadFile("/file.txt"));
        Assert.Equal("input\n", fileSystem.ReadFile("/file.txt.sed-tmp"));
        Assert.False(fileSystem.FileExists("/file.txt.sed-tmp.1"));
    }

    [Fact]
    public async Task Sed_InPlacePreservesTheOriginalWhenTemporaryOutputFails()
    {
        var fileSystem = new MockFileSystem { FailOpenFileAppends = true };
        fileSystem.AddFile("/file.txt", "input\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation(
            "sed",
            "-i",
            "s/input/output/",
            "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal("input\n", fileSystem.ReadFile("/file.txt"));
        Assert.False(fileSystem.FileExists("/file.txt.sed-tmp"));
        Assert.Equal("sed: /file.txt.sed-tmp: Write failed\n", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Sed_DoesNotReserveAnOutputBatchForEveryInputFile()
    {
        const int fileCount = 256;
        var fileSystem = new MockFileSystem();
        var arguments = new string[fileCount + 2];
        arguments[0] = "-n";
        arguments[1] = "d";
        for (var index = 0; index < fileCount; index++)
        {
            var path = $"/file-{index}.txt";
            fileSystem.AddFile(path, "input\n");
            arguments[index + 2] = path;
        }

        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(new CommandInvocation(
            "sed",
            arguments.Select(ShellValue.FromText).ToArray(),
            currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null)));

        var allocatedBytes = await MeasureAllocationsAsync(tool, fileSystem, expectedExitCode: 0);

        // Each file now owns its raw read buffer; an extra 32 KiB output batch per file
        // must still exceed the remaining allowance.
        const long InputBufferBytes = (long)fileCount * DelimitedRecordReader.RawReadBufferSize;
        const int OtherAllocationBytes = 4 * 1024 * 1024;
        Assert.True(
            allocatedBytes < InputBufferBytes + OtherAllocationBytes,
            $"Multi-file sed processing allocated {allocatedBytes} bytes.");
    }

    [Fact]
    public async Task Sed_InPlaceResetsLineAndLastAddressesForEachFile()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/first.txt", "one\ntwo\n");
        fileSystem.AddFile("/second.txt", "three\nfour\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation(
            "sed",
            "-i",
            "-e",
            "1i first",
            "-e",
            "$a last",
            "/first.txt",
            "/second.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("first\none\ntwo\nlast\n", fileSystem.ReadFile("/first.txt"));
        Assert.Equal("first\nthree\nfour\nlast\n", fileSystem.ReadFile("/second.txt"));
    }

    [Fact]
    public async Task Sed_InPlaceDoesNotCarryAddressRangesAcrossFiles()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/first.txt", "start\n");
        fileSystem.AddFile("/second.txt", "end\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation(
            "sed",
            "-i",
            "/start/,/end/c changed",
            "/first.txt",
            "/second.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, fileSystem.ReadFile("/first.txt"));
        Assert.Equal("end\n", fileSystem.ReadFile("/second.txt"));
    }

    [Theory]
    [InlineData("1!{p}", "two\nthree\n")]
    [InlineData("1{2p}", "")]
    [InlineData("1,2{p;p}", "one\none\ntwo\ntwo\n")]
    [InlineData("1,2{2p}", "two\n")]
    public async Task Sed_GroupedCommandsComposeAllAddressPredicates(
        string script,
        string expected)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("one\ntwo\nthree\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", script)));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(expected, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_GroupClosingBraceRequiresACommandSeparator()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("one\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", "{p}p")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(
            "sed: extra characters after command\n",
            fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Sed_BacktrackingRegexHasADeterministicWorkLimit()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput(new string('a', 100_000) + "\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation(
            "sed",
            @"s/^\(a*\)\1b$/x/")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Equal(
            "sed: regular expression match limit exceeded\n",
            fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Sed_InsertSupportsHighLineNumberAddresses()
    {
        var fileSystem = new MockFileSystem();
        var content = string.Concat(Enumerable.Range(1, 1100).Select(static line => $"line-{line}\n"));
        fileSystem.SetStandardInput(content);
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "1096i inserted")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);
        var output = fileSystem.GetOutput(FileDescriptor.StdOut);

        Assert.Equal(0, exitCode);
        Assert.Contains("line-1095\ninserted\nline-1096\n", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sed_SubstitutionPrintFlagHonorsQuietModeAndSuccess()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("cat\nother\ncat cat\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-n", "s/cat/dog/gp")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("dog\ndog dog\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_SubstitutionPrintFlagAddsToAutomaticOutput()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("cat\nother\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "s/cat/dog/p")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("dog\ndog\nother\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("s/cat/dog/", "dog")]
    [InlineData("p", "cat\ncat")]
    [InlineData("s/cat/dog/p", "dog\ndog")]
    public async Task Sed_DistinguishesAutomaticAndExplicitOutputForAnUnterminatedLine(
        string script,
        string expected)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("cat");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", script)));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(expected, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_SubstitutionPreservesAnUnterminatedFileInPlace()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "cat");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "-i", "s/cat/dog/", "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("dog", fileSystem.ReadFile("/file.txt"));
    }

    [Fact]
    public async Task Sed_SubstitutionKeepsSemanticLfSeparateFromTheInputTerminator()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("x\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "s/x/x\\n/")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("x\n\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_GlobalZeroWidthSubstitutionDoesNotMatchTheLineTerminator()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("a\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "s/$/X/g")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("aX\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_SubstitutionPreservesCarriageReturnInput()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("a\r\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "s/$/X/g")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("a\rX\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_SubstitutionPrintFlagComposesWithAddressesAndMultipleExpressions()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "cat cat\ncat cat\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation(
            "sed",
            "-n",
            "-e",
            "1s/cat/dog/gp",
            "-e",
            "2s/cat/bird/p",
            "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("dog dog\nbird cat\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData(@"s/\(a\)\(b\)/\2\1/g", "ab ab\n", "ba ba\n")]
    [InlineData(@"s/a/\$1/g", "a a\n", "$1 $1\n")]
    [InlineData("s/a/&x/g", "a a\n", "ax ax\n")]
    public async Task Sed_GlobalSubstitutionPreservesReplacementSemantics(
        string script,
        string input,
        string expected)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput(input);
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", script)));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(expected, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sed_GlobalSubstitutionAvoidsPerMatchReplacementAllocations()
    {
        var fileSystem = new MockFileSystem();
        var denseLine = new string('a', 4 * 1024) + "\n";
        fileSystem.AddFile("/file.txt", string.Concat(Enumerable.Repeat(denseLine, 20)));
        var invocation = new CommandInvocation(
            "sed",
            [ShellValue.FromText("-n"), ShellValue.FromText("s/a/b/g"), ShellValue.FromText("/file.txt")],
            currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null);
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(invocation));

        var allocatedBytes = await MeasureAllocationsAsync(tool, fileSystem, expectedExitCode: 0);

        Assert.True(
            allocatedBytes < 4 * 1024 * 1024,
            $"Dense global sed substitution allocated {allocatedBytes} bytes.");
    }

    [Fact]
    public async Task Sed_FirstSubstitutionDoesNotMaterializeAReplacementString()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", new string('a', 4 * 1024 * 1024) + "\n");
        var baselineTool = Assert.IsType<Sed>(SedTestTool.TryParse(new CommandInvocation(
            "sed",
            [ShellValue.FromText("s/z/x/"), ShellValue.FromText("/file.txt")],
            currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null)));
        var substitutionTool = Assert.IsType<Sed>(SedTestTool.TryParse(new CommandInvocation(
            "sed",
            [ShellValue.FromText("s/.*/&/"), ShellValue.FromText("/file.txt")],
            currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null)));

        var baselineAllocatedBytes = await MeasureAllocationsAsync(
            baselineTool,
            fileSystem,
            expectedExitCode: 0);
        var allocatedBytes = await MeasureAllocationsAsync(
            substitutionTool,
            fileSystem,
            expectedExitCode: 0);

        Assert.True(
            allocatedBytes < baselineAllocatedBytes + 16 * 1024 * 1024,
            $"First-only sed substitution allocated {allocatedBytes} bytes versus "
            + $"the {baselineAllocatedBytes}-byte no-match baseline.");
    }

    [Fact]
    public async Task Sed_ReusesDecodedPatternSpaceAcrossRegexSelectors()
    {
        const int selectorDepth = 16;
        var denseLine = new string('a', 4 * 1024) + "\n";
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", string.Concat(Enumerable.Repeat(denseLine, 100)));
        var baselineInvocation = new CommandInvocation(
            "sed",
            [ShellValue.FromText("-n"), ShellValue.FromText("/a/p"), ShellValue.FromText("/file.txt")],
            currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null);
        var nestedScript = string.Concat(Enumerable.Repeat("/a/{", selectorDepth))
            + "p"
            + new string('}', selectorDepth);
        var nestedInvocation = new CommandInvocation(
            "sed",
            [ShellValue.FromText("-n"), ShellValue.FromText(nestedScript), ShellValue.FromText("/file.txt")],
            currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null);
        var baselineTool = Assert.IsType<Sed>(SedTestTool.TryParse(baselineInvocation));
        var nestedTool = Assert.IsType<Sed>(SedTestTool.TryParse(nestedInvocation));

        var baselineAllocatedBytes = await MeasureAllocationsAsync(
            baselineTool,
            fileSystem,
            expectedExitCode: 0);
        var allocatedBytes = await MeasureAllocationsAsync(
            nestedTool,
            fileSystem,
            expectedExitCode: 0);

        Assert.True(
            allocatedBytes < baselineAllocatedBytes + 2 * 1024 * 1024,
            $"Nested sed selectors allocated {allocatedBytes} bytes versus "
            + $"the {baselineAllocatedBytes}-byte single-selector baseline.");
    }

    [Fact]
    public async Task Sed_UnknownSubstitutionFlagReturnsADiagnostic()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("cat\n");
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(BuildInvocation("sed", "s/cat/dog/x")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Equal("sed: unsupported substitution flag: x\n", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Sed_ReusesTextCommandBuffersAcrossDenseInput()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", string.Concat(Enumerable.Repeat("line\n", 10_000)));
        var invocation = new CommandInvocation(
            "sed",
            [ShellValue.FromText("-n"), ShellValue.FromText("/line/i inserted"), ShellValue.FromText("/file.txt")],
            currentDirectory: ShellPath.Root, [],
            stdOut: FileDescriptor.DevNull, stdIn: null, stdErr: null);
        var tool = Assert.IsType<Sed>(SedTestTool.TryParse(invocation));

        var allocatedBytes = await MeasureAllocationsAsync(tool, fileSystem, expectedExitCode: 0);

        Assert.True(
            allocatedBytes < 4 * 1024 * 1024,
            $"Dense sed text output allocated {allocatedBytes} bytes.");
    }

    [Fact]
    public async Task Find_LsPrintsUnixLikeMetadataForMatchingPaths()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile(
            "/file.txt",
            "data",
            new DateTimeOffset(2024, 01, 02, 03, 04, 05, TimeSpan.Zero));
        fileSystem.AddFile("/other.bin", "x");
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation(
            "find",
            "/",
            "-maxdepth",
            "1",
            "-name",
            "*.txt",
            "-ls")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(
            "0 1 -rwxrwxrwx 1 lokad lokad 4 Jan 02  2024 /file.txt\n",
            fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Stat_FormatAppendsItsRecordTerminatorAfterASemanticLf()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "data");
        var tool = Assert.IsType<Stat>(Stat.TryParse(BuildInvocation("stat", "-c", "value\n", "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("value\n\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Find_LsEscapesPathnamesLikeGnuFind()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile(
            "/file with\\slash.txt",
            "data",
            new DateTimeOffset(2024, 01, 02, 03, 04, 05, TimeSpan.Zero));
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation(
            "find",
            "/",
            "-maxdepth",
            "1",
            "-name",
            "*.txt",
            "-ls")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(
            "0 1 -rwxrwxrwx 1 lokad lokad 4 Jan 02  2024 /file\\ with\\\\slash.txt\n",
            fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Find_LsRespectsOrShortCircuiting()
    {
        var fileSystem = new MockFileSystem();
        var modifiedAt = new DateTimeOffset(2024, 01, 02, 03, 04, 05, TimeSpan.Zero);
        fileSystem.AddFile("/file.txt", "data", modifiedAt);
        fileSystem.AddFile("/other.bin", "x", modifiedAt);
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation(
            "find",
            "/file.txt",
            "/other.bin",
            "-name",
            "*.txt",
            "-o",
            "-ls")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(
            "0 1 -rwxrwxrwx 1 lokad lokad 1 Jan 02  2024 /other.bin\n",
            fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Find_NegatedLsStillExecutesTheAction()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile(
            "/file.txt",
            "data",
            new DateTimeOffset(2024, 01, 02, 03, 04, 05, TimeSpan.Zero));
        var tool = Assert.IsType<Find>(Find.TryParse(BuildInvocation(
            "find",
            "/file.txt",
            "!",
            "-ls")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(
            "0 1 -rwxrwxrwx 1 lokad lokad 4 Jan 02  2024 /file.txt\n",
            fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Head_AttachedLineCountConsumesTheShortOptionRemainder()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "one\ntwo\n");
        var tool = Assert.IsType<Head>(Head.TryParse(BuildInvocation("head", "-n1", "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("one\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Head_MultiDigitLegacyCountIsAccepted()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "one\ntwo\n");
        var tool = Assert.IsType<Head>(Head.TryParse(BuildInvocation("head", "-120", "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("one\ntwo\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    private static async Task<long> MeasureAllocationsAsync(
        IShellTool tool,
        MockFileSystem fileSystem,
        int expectedExitCode)
    {
        var allocatedBefore = GC.GetTotalAllocatedBytes(precise: true);
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);
        var allocatedBytes = GC.GetTotalAllocatedBytes(precise: true) - allocatedBefore;
        Assert.Equal(expectedExitCode, exitCode);
        return allocatedBytes;
    }

    private static CommandInvocation BuildInvocation(string command, params string[] arguments)
    {
        return new CommandInvocation(command, [.. arguments.Select(ShellValue.FromText)], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
    }
}
