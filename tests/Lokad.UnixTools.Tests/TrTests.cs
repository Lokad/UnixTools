using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed partial class TrTests
{
    [Fact]
    public async Task Tr_TranslatesBytes()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("abc cab\n");

        var tool = Assert.IsType<Tr>(Tr.TryParse(BuildInvocation("tr", "abc", "xyz")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("xyz zxy\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Tr_PadsShortSecondArrayWithLastByte()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("abcxyz");

        var tool = Assert.IsType<Tr>(Tr.TryParse(BuildInvocation("tr", "abc", "xy")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("xyyxyz", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Tr_TruncateSet1LeavesUnmappedBytes()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("abcxyz");

        var tool = Assert.IsType<Tr>(Tr.TryParse(BuildInvocation("tr", "-t", "abc", "xy")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("xycxyz", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Tr_DeletesBytes()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("abracadabra");

        var tool = Assert.IsType<Tr>(Tr.TryParse(BuildInvocation("tr", "-d", "ab")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("rcdr", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Tr_SqueezesRepeatedBytes()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("aaabbbccc\n");

        var tool = Assert.IsType<Tr>(Tr.TryParse(BuildInvocation("tr", "-s", "ab")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("abccc\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Tr_DeletesThenSqueezesUsingSecondArray()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("aaabbbcc");

        var tool = Assert.IsType<Tr>(Tr.TryParse(BuildInvocation("tr", "-ds", "ab", "c")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("c", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Tr_ComplementTranslatesOutsideSet()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("abc-123\n");

        var tool = Assert.IsType<Tr>(Tr.TryParse(BuildInvocation("tr", "-cs", "[:alnum:]", "[\\n*]")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("abc\n123\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Tr_TranslatesCharacterClassesForCaseConversion()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("Abc XyZ!");

        var tool = Assert.IsType<Tr>(Tr.TryParse(BuildInvocation("tr", "[:lower:]", "[:upper:]")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("ABC XYZ!", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Tr_ParsesEscapesRangesAndRepeats()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("a1b2c3\n");

        var tool = Assert.IsType<Tr>(Tr.TryParse(BuildInvocation("tr", "0-9", "[\\n*]")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("a\nb\nc\n\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Tr_RemovesNulBytes()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInputBytes([(byte)'a', 0, (byte)'b', 0, (byte)'c']);

        var tool = Assert.IsType<Tr>(Tr.TryParse(BuildInvocation("tr", "-d", "\\000")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        var output = fileSystem.GetOutputBytes(FileDescriptor.StdOut);
        Assert.True(output.AsSpan().SequenceEqual([(byte)'a', (byte)'b', (byte)'c']));
    }

    [Theory]
    [InlineData("[b*1048577]")]
    [InlineData("[\\377*2147483647]")]
    [InlineData("[\\303*524288][\\251*524289]")]
    [InlineData("[b*524288][c*524289]")]
    [InlineData("[b*1048576]c")]
    public async Task Tr_RejectsOversizedExpandedArray(string secondArray)
    {
        var fileSystem = new MockFileSystem();
        var tool = Assert.IsType<Error>(Tr.TryParse(BuildInvocation("tr", "a", secondArray)));

        Assert.Equal(2, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Equal("tr: expanded character array exceeds 1 MiB\n", fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Tr_RejectsOversizedFirstArrayFromCharacterClasses()
    {
        var firstArray = string.Concat(Enumerable.Repeat("[:print:]", 12_000));
        var fileSystem = new MockFileSystem();
        var tool = Assert.IsType<Error>(Tr.TryParse(BuildInvocation("tr", "-d", firstArray)));

        Assert.Equal(2, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Equal("tr: expanded character array exceeds 1 MiB\n", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Tr_AcceptsExpandedArrayAtLimit()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("a");
        var tool = Assert.IsType<Tr>(Tr.TryParse(BuildInvocation("tr", "a", "[b*1048575]c")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Equal("b", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Tr_AcceptsByteRepeatsAtLimit()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("ab");
        var tool = Assert.IsType<Tr>(Tr.TryParse(BuildInvocation("tr", "[a*524288]b", "[\\303*524288][\\251*524288]")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Equal("é", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData(1_048_576, 0)]
    [InlineData(1_048_577, 2)]
    public async Task Tr_BoundsLiteralArrayExpansion(int characterCount, int expectedExitCode)
    {
        var firstArray = new string('a', characterCount);
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("ab");
        var tool = Assert.IsAssignableFrom<IShellTool>(Tr.TryParse(BuildInvocation("tr", "-d", firstArray)));

        Assert.Equal(expectedExitCode, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Equal(expectedExitCode == 0 ? "b" : string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(
            expectedExitCode == 0 ? string.Empty : "tr: expanded character array exceeds 1 MiB\n",
            fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("2147483647")]
    [InlineData("524289")]
    [InlineData("524288")]
    public async Task Tr_MultibyteRepeatSyntaxRemainsLiteral(string count)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("ab");
        var tool = Assert.IsType<Tr>(Tr.TryParse(BuildInvocation("tr", "ab", "[é*" + count + "]")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Equal(new byte[] { (byte)'[', 0xc3 }, fileSystem.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("ab", "ab")]
    [InlineData("é", "\\303\\251")]
    public async Task Tr_EquivalenceClassRequiresOneByte(string characters, string diagnostic)
    {
        var fileSystem = new MockFileSystem();
        var tool = Assert.IsType<Error>(Tr.TryParse(BuildInvocation("tr", "-d", "[=" + characters + "=]")));

        Assert.Equal(1, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal($"tr: {diagnostic}: equivalence class operand must be a single character\n",
            fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Tr_FullByteRangeTerminatesAndTranslates()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInputBytes([0, 127, 255]);
        var tool = Assert.IsType<Tr>(Tr.TryParse(BuildInvocation("tr", "\\000-\\377", "x")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Equal("xxx", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Tr_DoubleDashAllowsHyphenOperand()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput("a-b-c");

        var tool = Assert.IsType<Tr>(Tr.TryParse(BuildInvocation("tr", "--", "-", "_")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("a_b_c", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Tr_EmptyInputReturnsSuccess()
    {
        var fileSystem = new MockFileSystem();

        var tool = Assert.IsType<Tr>(Tr.TryParse(BuildInvocation("tr", "a", "b")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Tr_InvalidDeleteOperandCountReturnsError()
    {
        var fileSystem = new MockFileSystem();

        var tool = Assert.IsType<Error>(Tr.TryParse(BuildInvocation("tr", "-d", "a", "b")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal(
            "tr: extra operand ‘b’\nOnly one string may be given when deleting without squeezing repeats.\n" +
            "Try 'tr --help' for more information.\n",
            fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Tr_HelpIsSupported()
    {
        var fileSystem = new MockFileSystem();

        var tool = Assert.IsType<Tr>(Tr.TryParse(BuildInvocation("tr", "--help")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Contains("Usage: tr", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public void Tr_TryParseRejectsOtherCommands()
    {
        Assert.Null(Tr.TryParse(BuildInvocation("cat")));
    }

    private static CommandInvocation BuildInvocation(string command, params string[] arguments)
    {
        var argumentBytes = new List<string>(arguments.Length);
        for (var index = 0; index < arguments.Length; index++)
            argumentBytes.Add(arguments[index]);

        return new CommandInvocation(command, argumentBytes.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
    }
}
