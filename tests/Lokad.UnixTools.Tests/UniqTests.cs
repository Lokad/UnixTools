using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class UniqTests
{
    [Theory]
    [InlineData(9)]
    [InlineData(64)]
    public async Task CountExactRepeatsAndFoldedMatchesWithNulTermination(int window)
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = window };
        host.SetStandardInput("Ab\0ab\0Ab\0Ab\0Ab\0Abc\0abc\0abc");
        var factory = UnixToolRegistry.CreateAll(UnixToolOptions.Default).Factories["uniq"];

        Assert.Equal(0, await factory(BuildInvocation("uniq", "-ciz")).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("      5 Ab\0      3 Abc\0", host.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task CountGroupsAcrossWindowsAndFinishAnUnterminatedGroup()
    {
        var host = new MockFileSystem();
        host.SetStandardInput(new string('\n', 65_538) + "last\nlast");
        var factory = UnixToolRegistry.CreateAll(UnixToolOptions.Default).Factories["uniq"];
        Assert.Equal(0, await factory(BuildInvocation("uniq", "-c")).ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("  65538 \n      2 last\n", host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("+1 a", "01\n02\n")]
    [InlineData("a +1", "01\n02\n")]
    [InlineData("+1 -- a", "01\n02\n")]
    [InlineData("+1 +2", "01\n")]
    [InlineData("+01 +2 +1", "01\n02\n")]
    [InlineData("+1 +1", "01\n02\n")]
    [InlineData("-s1 +2", "01\n")]
    [InlineData("+2 -s1", "01\n02\n")]
    [InlineData("--skip-chars=2 +1", "01\n02\n")]
    [InlineData("-s +2 a", "01\n")]
    [InlineData("+18446744073709551616", "01\n")]
    [InlineData("-- +1", "one\n")]
    [InlineData("./+1", "one\n")]
    [InlineData("+1x", "literal\n")]
    public async Task HistoricalCharacterSkipsDoNotRedirectOutput(string arguments, string expected)
    {
        const string input = "01\n11\n02\n";
        var host = new MockFileSystem { BeforeWritableOpen = _ => Assert.Fail("Unexpected output file") };
        host.SetStandardInput(input);
        host.AddFile("/a", input);
        host.AddFile("/+1", "one\n");
        host.AddFile("/+2", "two\n");
        host.AddFile("/+1x", "literal\n");
        var factory = UnixToolRegistry.CreateAll(UnixToolOptions.Default).Factories["uniq"];
        var tool = factory(BuildInvocation("uniq", arguments.Split(' ')));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(input, host.ReadFile("/a"));
        Assert.Equal("two\n", host.ReadFile("/+2"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("+1 a out", "/out", "01\n02\n")]
    [InlineData("a -- +1", "/+1", "01\n11\n02\n")]
    public async Task HistoricalCharacterSkipsRespectExplicitOutput(string arguments, string path, string expected)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", "01\n11\n02\n");
        var tool = Assert.IsType<Uniq>(Uniq.TryParse(BuildInvocation("uniq", arguments.Split(' '))));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.ReadFile(path));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-1", "a x\nc y\n")]
    [InlineData("-1 -f0", "a x\nb x\nc y\n")]
    [InlineData("-f0 -1", "a x\nc y\n")]
    [InlineData("-1c", "      2 a x\n      1 c y\n")]
    [InlineData("-c1", "      2 a x\n      1 c y\n")]
    [InlineData("-1 --skip-fields=2 -1", "a x\nc y\n")]
    public async Task Uniq_HistoricalCountsAndExplicitFieldsFollowArgumentOrder(string options, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("a x\nb x\nc y\n");
        var tool = Assert.IsType<Uniq>(Uniq.TryParse(BuildInvocation("uniq", options.Split(' '))));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData("-1 -2")]
    [InlineData("-1 -i2")]
    [InlineData("-12")]
    public async Task Uniq_AccumulatesDigitsAcrossGroupsAndRespectsTerminator(string options)
    {
        const string first = "a 2 3 4 5 6 7 8 9 10 11 12 z\n";
        const string second = "b 2 3 4 5 6 7 8 9 10 11 x z\n";
        const string third = "c 2 3 4 5 6 7 8 9 10 11 y q\n";
        var host = new MockFileSystem();
        host.AddFile("/-3", first + second + third);
        var tool = Assert.IsType<Uniq>(Uniq.TryParse(BuildInvocation("uniq", [.. options.Split(' '), "--", "-3"])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(first + third, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Uniq_LongRepeatedFlagGroupHasBoundedAllocations(bool invalidSuffix)
    {
        Uniq.TryParse(BuildInvocation("uniq", "-c"));
        var flags = "-" + new string('c', 32 * 1024) + (invalidSuffix ? "x" : "");
        var invocation = BuildInvocation("uniq", flags, "/file.txt");

        var before = GC.GetAllocatedBytesForCurrentThread();
        var tool = Uniq.TryParse(invocation);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // Keep allocations proportional to the group size, including errors.
        Assert.InRange(allocated, 0, 512 * 1024);
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\na\n");
        Assert.Equal(invalidSuffix ? 1 : 0,
            await Assert.IsAssignableFrom<IShellTool>(tool).ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Equal(invalidSuffix ? "" : "      2 a\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        var diagnostic = fileSystem.GetOutput(FileDescriptor.StdErr);
        if (invalidSuffix)
        {
            Assert.StartsWith("uniq: ", diagnostic);
            Assert.Contains("-x", diagnostic);
            Assert.InRange(diagnostic.Length, 1, 128);
        }
        else
            Assert.Empty(diagnostic);
    }

    [Fact]
    public async Task Uniq_RemovesDuplicates()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\na\nb\n");

        var tool = Assert.IsType<Uniq>(Uniq.TryParse(BuildInvocation("uniq", "/file.txt")));
        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));

        Assert.Equal("a\nb\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Uniq_CountsDuplicates()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\na\nb\n");

        var tool = Assert.IsType<Uniq>(Uniq.TryParse(BuildInvocation("uniq", "-c", "/file.txt")));
        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));

        Assert.Equal("      2 a\n      1 b\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Uniq_OnlyDuplicates()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\na\nb\n");

        var tool = Assert.IsType<Uniq>(Uniq.TryParse(BuildInvocation("uniq", "-d", "/file.txt")));
        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));

        Assert.Equal("a\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Uniq_OnlyUnique()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "a\na\nb\n");

        var tool = Assert.IsType<Uniq>(Uniq.TryParse(BuildInvocation("uniq", "-u", "/file.txt")));
        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));

        Assert.Equal("b\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Uniq_IgnoreCase()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "A\na\n");

        var tool = Assert.IsType<Uniq>(Uniq.TryParse(BuildInvocation("uniq", "-i", "/file.txt")));
        Assert.Equal(0, await tool.ExecuteAsync(fileSystem, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));

        Assert.Equal("A\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Uniq_TerminatesAnUnterminatedInputRecord()
    {
        var fileSystem = new MockFileSystem();
        fileSystem.AddFile("/file.txt", "value");

        var tool = Assert.IsType<Uniq>(Uniq.TryParse(BuildInvocation("uniq", "/file.txt")));
        await tool.ExecuteAsync(fileSystem, CancellationToken.None);

        Assert.Equal("value\n", fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task NamedOutputReplacesOldContentAndPreservesRawRecords()
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = 1 };
        host.AddFile("/input", [0xff, 10, 0, 0xff, 10, 0, 65]);
        host.AddFile("/output", "old content");

        Assert.Equal(0, await RunAsync(host, "-zz", "--zero-terminated", "input", "output"));
        Assert.Equal(new byte[] { 0xff, 10, 0, 65, 0 }, host.ReadFileBytes("/output"));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-", true)]
    [InlineData("./-", false)]
    public async Task DashAndExplicitFileAreDistinctOutputs(string output, bool standard)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("x\nx\n");
        host.AddFile("/-", "old");

        Assert.Equal(0, await RunAsync(host, "-", output));
        Assert.Equal(standard ? "x\n" : "", host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(standard ? "old" : "x\n", host.ReadFile("/-"));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("missing", "out", "missing: No such file or directory")]
    [InlineData("file", "missing/out", "missing/out: No such file or directory")]
    [InlineData("file", "missing/../out", "missing/../out: No such file or directory")]
    public async Task FailedOpenLeavesExistingOutputIntact(string input, string output, string message)
    {
        var host = new MockFileSystem();
        host.AddFile("/file", "source");
        host.AddFile("/out", "old");

        Assert.Equal(1, await RunAsync(host, input, output));
        Assert.Equal("old", host.ReadFile("/out"));
        Assert.Equal("uniq: " + message + "\n", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, host.ReadCallCount);
    }

    [Theory]
    [InlineData("input", false)]
    [InlineData("./input", true)]
    public async Task NamedOutputAliasFiltersTheOpenedSnapshot(string output, bool identities)
    {
        var host = new MockFileSystem { SupplyFileIdentities = identities };
        host.AddFile("/input", "a\na\nb\n");

        Assert.Equal(0, await RunAsync(host, "input", output));
        Assert.Equal("a\nb\n", host.ReadFile("/input"));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task ExtraOperandRejectedBeforeOpeningOutput()
    {
        var host = new MockFileSystem();
        host.BeforeWritableOpen = _ => throw new InvalidOperationException("unexpected output");
        Assert.Equal(1, await RunAsync(host, "-", "out", "extra"));
        Assert.Contains("extra operand", host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.ReadCallCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NamedOutputFailureReportsDestinationAndClosesBothDescriptors(bool writeFails)
    {
        var host = new MockFileSystem { FailOpenFileAppends = writeFails };
        host.AddFile("/input", "a\nb\n");
        FileDescriptor? destination = null;
        host.BeforeAppend = (descriptor, _, _) => destination ??= descriptor;
        host.AfterDescriptorClose = descriptor => descriptor == destination ? new OperationError("close failed\n") : null;

        Assert.Equal(1, await RunAsync(host, "input", "out"));
        Assert.Equal(writeFails ? "uniq: out: Write failed\n" : "uniq: out: close failed\n",
            host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("-f1", "  one same\ntwo same\nthree  same\n", "  one same\nthree  same\n")]
    [InlineData("--skip-fields=1", "x\u20031\ny\u20032\n", "x\u20031\ny\u20032\n")]
    [InlineData("-f2 -f0", "a\nb\n", "a\nb\n")]
    [InlineData("-s1", "éù\nàù\n", "éù\n")]
    [InlineData("--skip-chars=2", "😀a1\naa1\n", "😀a1\n")]
    [InlineData("-w1", "é\nà\n", "é\nà\n")]
    [InlineData("--check-chars=1", "😀a\n😀b\n", "😀a\n")]
    [InlineData("-w0", "a\nb\n", "a\n")]
    [InlineData("-w1 -w2", "aa\nab\n", "aa\nab\n")]
    [InlineData("-s9999999999999999999999", "a\nb\n", "a\n")]
    [InlineData("-f 1 -s2 -iw1", "a Xé1\nb ßé2\nc XZ3\n", "a Xé1\nc XZ3\n")]
    public async Task ComparisonKeysRetainTheFirstCompleteRecord(string options, string input, string expected)
    {
        var host = new MockFileSystem { MaximumReadWindowBytes = 1 };
        host.SetStandardInput(input);

        Assert.Equal(0, await RunAsync(host, options.Split(' ')));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-Di", "A\na\na\nC\nc\n")]
    [InlineData("-iD -u", "A\na\nC\n")]
    [InlineData("-i --all-repeated=se", "A\na\na\n\nC\nc\n")]
    [InlineData("-i --all-repeated=pre --all-repeated=n", "A\na\na\nC\nc\n")]
    [InlineData("-i --group=pre", "\nA\na\na\n\nb\n\nC\nc\n")]
    [InlineData("-i --group=p --group=a", "A\na\na\n\nb\n\nC\nc\n\n")]
    [InlineData("-i --group=a --group=b", "\nA\na\na\n\nb\n\nC\nc\n\n")]
    [InlineData("-i --all-repeated=separate", "A\na\na\n\nC\nc\n")]
    [InlineData("-i --all-repeated=prepend", "\nA\na\na\n\nC\nc\n")]
    [InlineData("-i --all-repeated=prepend -D", "A\na\na\nC\nc\n")]
    [InlineData("-i --group", "A\na\na\n\nb\n\nC\nc\n")]
    [InlineData("-i --group=append", "A\na\na\n\nb\n\nC\nc\n\n")]
    [InlineData("-i --group=both", "\nA\na\na\n\nb\n\nC\nc\n\n")]
    public async Task GroupingEmitsOriginalRecordsAndSeparatesSelectedGroups(string options, string expected)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("A\na\na\nb\nC\nc");

        Assert.Equal(0, await RunAsync(host, options.Split(' ')));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-Dc")]
    [InlineData("-c --all-repeated")]
    [InlineData("-d --group=both")]
    [InlineData("--group=n --group=a")]
    [InlineData("--group= --group=b")]
    [InlineData("--all-repeated=a --all-repeated=pre")]
    [InlineData("--all-repeated=both")]
    [InlineData("--group=bad --group=separate")]
    [InlineData("--count=false")]
    [InlineData("-s-1 -s0")]
    [InlineData("-wNaN -w1")]
    [InlineData("--skip-fields=-1 -f1")]
    public async Task RejectsInvalidCombinationsBeforeOpeningEitherFile(string options)
    {
        var host = new MockFileSystem();
        host.BeforeWritableOpen = _ => throw new InvalidOperationException("unexpected output");
        host.BeforeGetPathInfo = _ => throw new InvalidOperationException("unexpected input");
        Assert.Equal(1, await RunAsync(host, [.. options.Split(' '), "input", "output"]));
        Assert.NotEmpty(host.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(host.GetOutput(FileDescriptor.StdOut));
    }

    private static Task<int> RunAsync(MockFileSystem host, params string[] arguments) =>
        Assert.IsAssignableFrom<IShellTool>(Uniq.TryParse(BuildInvocation("uniq", arguments)))
            .ExecuteAsync(host, CancellationToken.None);
}
