using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed class SortTests
{
    [Theory]
    [InlineData("./míssing file")]
    [InlineData("/a/../missing.txt")]
    public async Task Sort_MissingInputKeepsDisplayPath(string path)
    {
        var host = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.TextToolBytes) };
        var tool = Assert.IsType<Sort>(Sort.TryParse(BuildInvocation("sort", path)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));

        Assert.Equal(Utf8Text.Encode($"sort: {path}: No such file or directory\n").ToArray(),
            host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Equal(0, host.ReadCallCount);
    }

    [Theory]
    [InlineData("", "sort: empty tab\n")]
    [InlineData("\\t", "sort: multi-character tab ‘\\\\t’\n")]
    [InlineData("$\\t", "sort: multi-character tab ‘$\\\\t’\n")]
    [InlineData("$ab", "sort: multi-character tab ‘$ab’\n")]
    [InlineData("::", "sort: multi-character tab ‘::’\n")]
    [InlineData("é", "sort: multi-character tab ‘é’\n")]
    [InlineData("🙂", "sort: multi-character tab ‘🙂’\n")]
    [InlineData("a b", "sort: multi-character tab ‘a b’\n")]
    [InlineData("a'b", "sort: multi-character tab ‘a'b’\n")]
    [InlineData("a\"b", "sort: multi-character tab ‘a\"b’\n")]
    [InlineData("a’b", "sort: multi-character tab ‘a\\’b’\n")]
    [InlineData("a‘b", "sort: multi-character tab ‘a‘b’\n")]
    [InlineData("a\nb", "sort: multi-character tab ‘a\\nb’\n")]
    [InlineData("a\rb", "sort: multi-character tab ‘a\\rb’\n")]
    [InlineData("a\u0001b", "sort: multi-character tab ‘a\\001b’\n")]
    [InlineData("a\u007fb", "sort: multi-character tab ‘a\\177b’\n")]
    [InlineData("a\u0085b", "sort: multi-character tab ‘a\\302\\205b’\n")]
    [InlineData("a\u2028b", "sort: multi-character tab ‘a\\342\\200\\250b’\n")]
    [InlineData("a\u2029b", "sort: multi-character tab ‘a\\342\\200\\251b’\n")]
    [InlineData("a\u0378b", "sort: multi-character tab ‘a\\315\\270b’\n")]
    [InlineData("a\u200bb", "sort: multi-character tab ‘a\u200bb’\n")]
    [InlineData("a\\ b", "sort: multi-character tab ‘a\\\\ b’\n")]
    [InlineData("a\\’b", "sort: multi-character tab ‘a\\\\\\’b’\n")]
    public async Task Sort_InvalidFieldSeparatorFailsBeforeInputReads(string separator, string diagnostic)
    {
        var fileSystem = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.TextToolBytes) };
        var tool = Assert.IsType<Error>(
            Sort.TryParse(BuildInvocation("sort", "-t", separator, "/missing.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Equal(diagnostic, fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, fileSystem.ReadCallCount);
        Assert.Equal(0, fileSystem.OpenFileCount);
    }

    [Theory]
    [InlineData("\t", "\t")]
    [InlineData(":", ":")]
    [InlineData("$", "$")]
    [InlineData("\\", "\\")]
    [InlineData(" ", " ")]
    [InlineData("\r", "\r")]
    [InlineData("\\0", "\0")]
    public async Task Sort_FieldSeparatorUsesExpandedByte(string separator, string delimiter)
    {
        var fileSystem = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.TextToolBytes) };
        fileSystem.AddFile("/file.txt", $"a{delimiter}2\nc{delimiter}10\nb{delimiter}1\n");
        var tool = Assert.IsType<Sort>(
            Sort.TryParse(BuildInvocation("sort", "-t", separator, "-k2,2nr", "/file.txt")));

        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal($"c{delimiter}10\na{delimiter}2\nb{delimiter}1\n",
            fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Sort_DefaultLexicographic()
    {
        var fileSystem = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.TextToolBytes) };
        fileSystem.AddFile("/file.txt", "b\nc\na\n");

        var tool = Assert.IsType<Sort>(Sort.TryParse(BuildInvocation("sort", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("a\nb\nc\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sort_Numeric()
    {
        var fileSystem = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.TextToolBytes) };
        fileSystem.AddFile("/file.txt", "10\n2\n1\n");

        var tool = Assert.IsType<Sort>(Sort.TryParse(BuildInvocation("sort", "-n", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("1\n2\n10\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sort_Reverse()
    {
        var fileSystem = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.TextToolBytes) };
        fileSystem.AddFile("/file.txt", "a\nb\n");

        var tool = Assert.IsType<Sort>(Sort.TryParse(BuildInvocation("sort", "-r", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("b\na\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sort_Unique()
    {
        var fileSystem = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.TextToolBytes) };
        fileSystem.AddFile("/file.txt", "a\na\nb\n");

        var tool = Assert.IsType<Sort>(Sort.TryParse(BuildInvocation("sort", "-u", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("a\nb\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sort_UniqueKeepsFirstInputWithManyEqualKeys()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput(string.Concat(Enumerable.Range(0, 64).Select(index => $"{63 - index}:A:{index % 2}\n")));
        var tool = Assert.IsType<Sort>(Sort.TryParse(BuildInvocation("sort", "-u", "-t:", "-k2,2", "-k3,3n")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Equal("63:A:0\n62:A:1\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Sort_KeySelection()
    {
        var fileSystem = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.TextToolBytes) };
        fileSystem.AddFile("/file.txt", "b,2\na,1\nc,0\n");

        var tool = Assert.IsType<Sort>(Sort.TryParse(BuildInvocation("sort", "-t", ",", "-k", "2,2", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("c,0\na,1\nb,2\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sort_KeySelection_ShortFormat()
    {
        var fileSystem = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.TextToolBytes) };
        fileSystem.AddFile("/file.txt", "a,0,0,0,2\nb,0,0,0,1\n");

        var tool = Assert.IsType<Sort>(Sort.TryParse(BuildInvocation("sort", "-t", ",", "-k5", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("b,0,0,0,1\na,0,0,0,2\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sort_KeySelection_NumericReverseSuffixes()
    {
        var fileSystem = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.TextToolBytes) };
        fileSystem.AddFile("/file.txt", "b 2\na 10\nc 1\n");

        var tool = Assert.IsType<Sort>(Sort.TryParse(BuildInvocation("sort", "-k2nr", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("a 10\nb 2\nc 1\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Sort_KeySelection_RangeNumericReverseSuffixes()
    {
        var fileSystem = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.TextToolBytes) };
        fileSystem.AddFile("/file.tsv", "b\t2\na\t10\nc\t1\n");

        var tool = Assert.IsType<Sort>(Sort.TryParse(BuildInvocation("sort", "-t", "\t", "-k2,2nr", "/file.tsv")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("a\t10\nb\t2\nc\t1\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Sort_HelpPrintsUsage()
    {
        var fileSystem = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.TextToolBytes) };

        var tool = Assert.IsType<TextToolHelp>(Sort.TryParse(BuildInvocation("sort", "--help")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Contains("Usage: sort", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("--key=KEY", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Sort_KeySelection_MapsComparatorSuffixes()
    {
        var fileSystem = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.TextToolBytes) };
        fileSystem.AddFile("/versions.txt", "a v2\nb v10\nc v1\n");

        var tool = Assert.IsType<Sort>(Sort.TryParse(BuildInvocation("sort", "-k2V", "/versions.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("c v1\na v2\nb v10\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Sort_KeySelection_ReverseSuffixDoesNotReverseTieBreak()
    {
        var fileSystem = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.TextToolBytes) };
        fileSystem.AddFile("/file.txt", "b x\na x\n");

        var tool = Assert.IsType<Sort>(Sort.TryParse(BuildInvocation("sort", "-k2r", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("a x\nb x\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Sort_RandomSortReturnsDeterministicDiagnostic()
    {
        var fileSystem = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.TextToolBytes) };

        var tool = Assert.IsType<Error>(Sort.TryParse(BuildInvocation("sort", "-R")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Contains("deterministic", fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sort_FoldCase()
    {
        var fileSystem = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.TextToolBytes) };
        fileSystem.AddFile("/file.txt", "b\nA\n");

        var tool = Assert.IsType<Sort>(Sort.TryParse(BuildInvocation("sort", "-f", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("A\nb\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sort_Version()
    {
        var fileSystem = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.TextToolBytes) };
        fileSystem.AddFile("/file.txt", "v2\nv10\nv1\n");

        var tool = Assert.IsType<Sort>(Sort.TryParse(BuildInvocation("sort", "-V", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("v1\nv2\nv10\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sort_HumanNumeric()
    {
        var fileSystem = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.TextToolBytes) };
        fileSystem.AddFile("/file.txt", "2K\n1K\n");

        var tool = Assert.IsType<Sort>(Sort.TryParse(BuildInvocation("sort", "-h", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("1K\n2K\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Sort_GeneralNumeric_UsesLeadingNumber()
    {
        var fileSystem = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.TextToolBytes) };
        fileSystem.AddFile("/file.txt", "10 a\n2 b\n");

        var tool = Assert.IsType<Sort>(Sort.TryParse(BuildInvocation("sort", "-g", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("2 b\n10 a\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Sort_Numeric_AllowsLargeValues()
    {
        var fileSystem = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.TextToolBytes) };
        fileSystem.AddFile("/file.txt", "2147483648\n10\n");

        var tool = Assert.IsType<Sort>(Sort.TryParse(BuildInvocation("sort", "-n", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("10\n2147483648\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("", '\n')]
    [InlineData("-u", '\n')]
    [InlineData("-gu", '\n')]
    [InlineData("-z", '\0')]
    [InlineData("-zu", '\0')]
    public async Task Sort_RejectsExcessiveRecordMetadata(string option, char terminator)
    {
        var input = new byte[2 * 1024 * 1024];
        input.AsSpan().Fill((byte)terminator);
        var fileSystem = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.TextToolBytes) };
        fileSystem.SetStandardInputBytes(input);
        var arguments = option.Length == 0 ? Array.Empty<string>() : new[] { option };
        var tool = Assert.IsType<Sort>(Sort.TryParse(BuildInvocation("sort", arguments)));

        await Assert.ThrowsAsync<MemoryBudgetExceededException>(() => tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.InRange(fileSystem.ReadBytesConsumed, 1, input.Length - 1);
    }

    [Theory]
    [InlineData("-k1,1")]
    [InlineData("-k1,1g")]
    public async Task Sort_ChargesEveryRetainedKeyToMemoryBudget(string key)
    {
        var input = new byte[2 * 1024 * 1024];
        input.AsSpan().Fill((byte)'\n');
        const long MemoryBudgetBytes = 2 * 1024 * 1024;
        var fileSystem = new MockFileSystem { MemoryBudget = new MemoryGovernor(MemoryBudgetBytes) };
        fileSystem.AddFile("/input", input);
        var arguments = Enumerable.Repeat(key, 32).Append("/input").ToArray();
        var tool = Assert.IsType<Sort>(Sort.TryParse(BuildInvocation("sort", arguments)));

        await Assert.ThrowsAsync<MemoryBudgetExceededException>(() => tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.InRange(fileSystem.ReadBytesConsumed, 1, input.Length / 4);
        Assert.Equal(0, fileSystem.OpenFileCount);
    }

    [Fact]
    public async Task Sort_GeneralNumericConvertsLongMantissasWithBoundedWorkspace()
    {
        var first = new string('1', 6_000_000) + "e-5999999\n";
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/input", first + "1\n2\n");
        var tool = Assert.IsType<Sort>(Sort.TryParse(BuildInvocation("sort", "-gu", "/input")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Equal("1\n" + first + "2\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, fileSystem.OpenFileCount);
    }

    [Fact]
    public async Task Sort_ReusesGeneralNumericWorkspaceAcrossRecords()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput(string.Concat(Enumerable.Repeat("1e400\n", 2048)));
        var tool = Assert.IsType<Sort>(Sort.TryParse(BuildInvocation("sort", "-gu")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Equal("1e400\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Sort_GeneralNumericCancelsLongMantissaWithExponent()
    {
        var first = "1" + new string('0', 100_001) + "e-100001\n";
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput(first + "1\n");
        var tool = Assert.IsType<Sort>(Sort.TryParse(BuildInvocation("sort", "-gu")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Equal(first, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sort_RejectsOversizedRecordBeforeReadingItAll(bool terminated)
    {
        var input = new byte[64 * 1024 * 1024];
        input.AsSpan().Fill((byte)'x');
        if (terminated)
            input[^1] = (byte)'\n';
        var fileSystem = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.TextToolBytes) };
        fileSystem.AddFile("/input", input);
        var tool = Assert.IsType<Sort>(Sort.TryParse(BuildInvocation("sort", "/input")));

        await Assert.ThrowsAsync<MemoryBudgetExceededException>(() => tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.InRange(fileSystem.ReadBytesConsumed, 1, input.Length - 1);
        Assert.Equal(0, fileSystem.OpenFileCount);
    }

    [Fact]
    public async Task Sort_SharesMemoryBudgetAcrossFiles()
    {
        var input = new byte[600 * 1024];
        input.AsSpan().Fill((byte)'\n');
        var fileSystem = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.TextToolBytes) };
        fileSystem.AddFile("/first", input);
        fileSystem.AddFile("/second", input);
        var tool = Assert.IsType<Sort>(Sort.TryParse(BuildInvocation("sort", "/first", "/second")));

        await Assert.ThrowsAsync<MemoryBudgetExceededException>(() => tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.InRange(fileSystem.ReadBytesConsumed, input.Length + 1, 2 * input.Length - 1);
        Assert.Equal(0, fileSystem.OpenFileCount);
    }

    [Fact]
    public async Task Sort_ChargesFullBackingBuffersForTinyFiles()
    {
        var fileSystem = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.TextToolBytes) };
        fileSystem.AddFile("/tiny", "x\n");
        var paths = new string[4096];
        Array.Fill(paths, "/tiny");
        var tool = Assert.IsType<Sort>(Sort.TryParse(BuildInvocation("sort", paths)));

        await Assert.ThrowsAsync<MemoryBudgetExceededException>(() => tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.True(fileSystem.ReadCallCount < paths.Length);
        Assert.Equal(0, fileSystem.OpenFileCount);
    }

    [Fact]
    public async Task CancellationAfterCollectionReleasesKeysBeforeOutput()
    {
        using var cancellation = new CancellationTokenSource();
        var budget = new MemoryGovernor(TestMemoryBudget.TextToolBytes);
        var host = new MockFileSystem { MemoryBudget = budget };
        host.AddFile("/input", "a 2\nb 1\n");
        host.AfterDescriptorClose = _ =>
        {
            cancellation.Cancel();
            return null;
        };
        var tool = Assert.IsType<Sort>(Sort.TryParse(BuildInvocation("sort", "-k2,2n", "/input")));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(host, cancellation.Token));
        Assert.Equal(0, budget.ReservedBytes);
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, host.AppendCallCount);
    }

    [Fact]
    public async Task Sort_ClosesInputOnCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        var fileSystem = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.TextToolBytes) };
        fileSystem.AddFile("/input", "a\n");
        fileSystem.BeforeReadBuffer = _ =>
        {
            cancellation.Cancel();
            cancellation.Token.ThrowIfCancellationRequested();
        };
        var tool = Assert.IsType<Sort>(Sort.TryParse(BuildInvocation("sort", "/input")));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tool.ExecuteAsync(fileSystem, cancellation.Token));
        Assert.Equal(0, fileSystem.OpenFileCount);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    public async Task Sort_StopsWritingWhenOutputCloses(int failureExitCode)
    {
        var fileSystem = new MockFileSystem
        {
            AppendRemainsOpen = false,
            AppendError = failureExitCode == 0 ? null : new OperationError("Write failed\n")
        };
        fileSystem.SetStandardInput(new string('\n', 128 * 1024));
        var tool = Assert.IsType<Sort>(Sort.TryParse(BuildInvocation("sort")));

        Assert.Equal(failureExitCode == 0 ? 0 : 1, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Equal(failureExitCode == 0 ? 1 : 0, fileSystem.AppendCallCount);
    }

    [Fact]
    public async Task Sort_NumericPreservesRecordsAcrossShortReads()
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = 3 };
        var numbers = Enumerable.Range(1, 5000);
        host.SetStandardInput(string.Join('\n', numbers.Reverse()) + "\n");
        var tool = Assert.IsType<Sort>(Sort.TryParse(BuildInvocation("sort", "-n")));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(string.Join('\n', numbers) + "\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Sort_GeneralNumeric_PreservesExponentAndPrefixParsing()
    {
        var fileSystem = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.TextToolBytes) };
        fileSystem.SetStandardInput("2e2x\n.5x\n-3.5x\n10e-x\n+2e1x\n");
        var tool = Assert.IsType<Sort>(Sort.TryParse(BuildInvocation("sort", "-g")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Equal("-3.5x\n.5x\n10e-x\n+2e1x\n2e2x\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-u", '\n')]
    [InlineData("-zu", '\0')]
    public async Task Sort_UniquePreservesRecordsAcrossReadBuffers(string option, char terminator)
    {
        var first = new string('a', 64 * 1024 + 1);
        var second = new string('b', 64 * 1024 + 1);
        var fileSystem = new MockFileSystem { MemoryBudget = new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.TextToolBytes) };
        fileSystem.SetStandardInput($"{second}{terminator}{first}{terminator}{second}{terminator}{first}");
        var tool = Assert.IsType<Sort>(Sort.TryParse(BuildInvocation("sort", option)));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Equal($"{first}{terminator}{second}{terminator}", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    /// <summary>
    /// Builds a tool invocation from already-expanded arguments.
    /// </summary>
    private static CommandInvocation BuildInvocation(string command, params string[] arguments)
        => new(command, arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], null, null, null);
}
