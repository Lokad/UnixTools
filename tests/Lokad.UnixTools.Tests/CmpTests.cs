using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Tests.EndToEnd;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed class CmpTests
{
    [Theory]
    [InlineData("-i2:0 -i0", "abX", "X", 1)]
    [InlineData("-i2:0 -i0", "abc", "abc", 0)]
    [InlineData("-i2:0 --ignore-initial=1", "abc", "abc", 0)]
    [InlineData("-i2:0 -i0:0", "abX", "X", 0)]
    [InlineData("-i0:2 -i0", "X", "abX", 0)]
    [InlineData("-i1 -i2:0", "abX", "bX", 0)]
    public async Task RepeatedSkipsDistinguishScalarAndPairedValues(string options, string left, string right, int status)
    {
        var host = new MockFileSystem();
        host.AddFile("/a", left);
        host.AddFile("/b", right);
        var tool = Assert.IsType<Cmp>(Cmp.TryParse(BuildInvocation("cmp", ["-s", ..options.Split(' '), "a", "b"])));
        Assert.Equal(status, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-n0 -n1", 0, "")]
    [InlineData("-n1 --bytes=0", 0, "")]
    [InlineData("-i1 -i0", 1, "/a /b differ: byte 11, line 2\n")]
    [InlineData("-i1 --ignore-initial=0:0 -n10", 0, "")]
    [InlineData("-i0x2 --bytes=011", 0, "")]
    [InlineData("-i1:0 -i0:1 -n0b1010", 0, "")]
    [InlineData("-i2 -n1K", 1, "/a /b differ: byte 10, line 1\n")]
    [InlineData("-l -n4", 1, "1 141 142\n")]
    [InlineData("-l -n10", 1, " 1 141 142\n")]
    [InlineData("-l -i3", 1, "9  71 130\n")]
    [InlineData("--print-chars", 1, "/a /b differ: byte 1, line 1 is 141 a 142 b\n")]
    [InlineData("--print-chars -b --print-chars", 1, "/a /b differ: byte 1, line 1 is 141 a 142 b\n")]
    [InlineData("--print-chars --print-bytes -l", 1, " 1 141 a    142 b\n12  71 9    130 X\n")]
    [InlineData("-s --print-chars", 1, "")]
    [InlineData("-cc", 1, "/a /b differ: byte 1, line 1 is 141 a 142 b\n")]
    [InlineData("-s -c", 1, "")]
    [InlineData("-lbc", 1, " 1 141 a    142 b\n12  71 9    130 X\n")]
    [InlineData("-lb", 1, " 1 141 a    142 b\n12  71 9    130 X\n")]
    public async Task RepeatedLimitsIntersectAndPositionsStartAfterSkips(string options, int code, string expected)
    {
        var tree = EndToEndHarness.BuildTree([("/a", "a\n0123456789"), ("/b", "b\n012345678X")]);
        await using var result = await EndToEndHarness.RunScriptAsync("cmp " + options + " /a /b", tree);
        Assert.Equal(code, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("cmp /a /b 2 1")]
    [InlineData("cmp -i2:1 /a /b")]
    [InlineData("cmp -i2:0 /a /b 0 1")]
    [InlineData("cmp -i2:1 /a")]
    public async Task SeparateOffsetsAndImplicitStdin(string command)
    {
        var tree = EndToEndHarness.BuildTree([("/a", "xybody"), ("/b", "zbody")]);
        await using var result = await EndToEndHarness.RunScriptAsync(command, tree, "zbody"u8.ToArray());
        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-n08 -n1")]
    [InlineData("-n-1")]
    [InlineData("-n1b")]
    [InlineData("-i:2")]
    [InlineData("-i1:")]
    [InlineData("-i1:2:3")]
    public async Task InvalidRangesFailBeforeOpeningInputs(string options)
    {
        await using var result = await EndToEndHarness.RunScriptAsync("cmp " + options + " /missing /other", EndToEndHarness.BuildTree([]));
        Assert.Equal(2, result.ExitCode);
        Assert.DoesNotContain("missing", result.StdErr);
        Assert.Contains("invalid", result.StdErr);
        Assert.Empty(result.StdOut);
    }

    [Fact]
    public async Task PrintBytesShowsMetaAndControlNotation()
    {
        var host = new MockFileSystem();
        host.AddFile("/left", [255]);
        host.AddFile("/right", [0]);
        var tool = Assert.IsType<Cmp>(Cmp.TryParse(new CommandInvocation("cmp",
            new[] { "--print-bytes", "/left", "/right" }.Select(ShellValue.FromText).ToArray(),
            ShellPath.Root, [], null, null, null)));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal("/left /right differ: byte 1, line 1 is 377 M-^?   0 ^@\n", host.GetOutput(FileDescriptor.StdOut));
    }

    [Theory]
    [InlineData(0, "xybody")]
    [InlineData(1, "ody")]
    public async Task LimitDoesNotConsumeTheRestOfStdin(int limit, string remainder)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            $"cmp -n{limit} -i2:0 - /a && cat", EndToEndHarness.BuildTree([("/a", "body")]), "xybody"u8.ToArray());
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(remainder, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-l")]
    [InlineData("--verbose")]
    public async Task Verbose_ListsBytePositionsAndOctalValues(string option)
    {
        var host = new MockFileSystem();
        host.AddFile("/left", [0, 7, 8, 63, 64, 255, 13, 10, 97]);
        host.AddFile("/right", [1, 8, 9, 64, 65, 254, 10, 10, 98]);
        var tool = Assert.IsType<Cmp>(Cmp.TryParse(new CommandInvocation("cmp", [ShellValue.FromText(option), ShellValue.FromText("/left"), ShellValue.FromText("/right")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        var exitCode = await tool.ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal("1   0   1\n2   7  10\n3  10  11\n4  77 100\n5 100 101\n6 377 376\n7  15  12\n9 141 142\n",
            host.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, host.GetOutput(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
    }

    [Theory]
    [InlineData("", "", 0, "", "")]
    [InlineData("same", "same", 0, "", "")]
    [InlineData("", "a", 1, "", "cmp: EOF on /left which is empty\n")]
    [InlineData("a\nb", "a\n", 1, "", "cmp: EOF on /right after byte 2\n")]
    [InlineData("ax", "abc", 1, "2 170 142\n", "cmp: EOF on /left after byte 2\n")]
    public async Task Verbose_PreservesEqualityAndReportsShorterInput(
        string left, string right, int exitCode, string stdout, string stderr)
    {
        var tree = EndToEndHarness.BuildTree([("/left", left), ("/right", right)]);

        await using var result = await EndToEndHarness.RunScriptAsync("cmp -l /left /right", tree);

        Assert.Equal(exitCode, result.ExitCode);
        Assert.Equal(stdout, result.StdOut);
        Assert.Equal(stderr, result.StdErr);
    }

    [Theory]
    [InlineData("cmp -l - /file")]
    [InlineData("/usr/bin/cmp --verbose - /file")]
    public async Task Verbose_AcceptsStandardInput(string script)
    {
        var tree = EndToEndHarness.BuildTree([("/file", "axd\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync(script, tree, "abc\n"u8.ToArray());

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("2 142 170\n3 143 144\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Theory]
    [InlineData("-sl")]
    [InlineData("-ls")]
    [InlineData("--silent --verbose")]
    public async Task Verbose_RejectsSilentModeBeforeOpeningInputs(string options)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            $"cmp {options} /missing /missing", EndToEndHarness.BuildTree([]));

        Assert.Equal(2, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal("cmp: options -l and -s are incompatible\n", result.StdErr);
    }

    [Fact]
    public async Task Verbose_StreamsIntoHead()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/left", new string('a', 256 * 1024)),
            ("/right", new string('b', 256 * 1024))]);

        await using var result = await EndToEndHarness.RunScriptAsync("cmp -l /left /right | head -3", tree);

        // Shell pipelines preserve cmp's status 1 for different inputs.
        Assert.Equal(1, result.ExitCode);
        Assert.Equal("     1 141 142\n     2 141 142\n     3 141 142\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Verbose_BatchesOutputAndKeepsReadsBounded()
    {
        var host = new MockFileSystem();
        host.AddFile("/left", new string('a', 256 * 1024));
        host.AddFile("/right", new string('b', 256 * 1024));
        host.BeforeReadBuffer = buffer => Assert.InRange(buffer, 1, 64 * 1024);

        var exitCode = await CreateVerboseTool().ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.StartsWith("     1 141 142\n     2 141 142\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.EndsWith("262144 141 142\n", host.GetOutput(FileDescriptor.StdOut));
        Assert.InRange(host.AppendCallCount, 2, 100);
        Assert.Equal(0, host.OpenFileCount);
    }

    [Fact]
    public async Task Verbose_AlignsShortReadsAcrossInputBufferBoundaries()
    {
        var host = CreateQueuedHost();
        var prefix = new byte[64 * 1024];
        prefix[^1] = 1;
        host.EnqueueByteReadResult(prefix, ByteReadResult.Success(prefix.Length, reachedEoF: false));
        host.EnqueueByteReadResult(prefix.AsMemory(0, 1), ByteReadResult.Success(1, reachedEoF: false));
        host.EnqueueByteReadResult(new byte[prefix.Length - 1], ByteReadResult.Success(prefix.Length - 1, reachedEoF: false));
        host.EnqueueByteReadResult(new byte[] { 2, 3 }, ByteReadResult.Success(2, reachedEoF: true));
        host.EnqueueByteReadResult(new byte[] { 4 }, ByteReadResult.Success(1, reachedEoF: false));
        host.EnqueueByteReadResult(new byte[] { 5 }, ByteReadResult.Success(1, reachedEoF: true));
        for (var index = 0; index < 3; index++)
            host.EnqueueAppendResult(DescriptorWriteResult.Open);

        var exitCode = await CreateVerboseTool().ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(1, exitCode);
        Assert.Equal("65536   1   0\n65537   2   4\n65538   3   5\n",
            Utf8Text.Decode(host.Appends.SelectMany(append => append.Content.ToArray()).ToArray()));
        Assert.Equal([new FileDescriptor(4), new FileDescriptor(5)], host.ClosedDescriptors);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(7, 2)]
    public async Task Verbose_StopsReadingWhenOutputClosesOrFails(int outputFailure, int expectedExitCode)
    {
        var host = CreateQueuedHost();
        // No further reads are queued: a closed consumer must stop comparison immediately.
        host.EnqueueByteReadResult("a"u8.ToArray(), ByteReadResult.Success(1, reachedEoF: false));
        host.EnqueueByteReadResult("b"u8.ToArray(), ByteReadResult.Success(1, reachedEoF: false));
        host.EnqueueAppendResult(outputFailure == 0
            ? DescriptorWriteResult.Closed
            : DescriptorWriteResult.Failure(new OperationError("Write failed\n")));

        var exitCode = await CreateVerboseTool().ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(expectedExitCode, exitCode);
        Assert.Single(host.Appends);
        Assert.Equal([new FileDescriptor(4), new FileDescriptor(5)], host.ClosedDescriptors);
    }

    [Fact]
    public async Task Verbose_PreservesListedDifferencesOnLaterReadFailure()
    {
        var host = CreateQueuedHost();
        host.EnqueueByteReadResult("a"u8.ToArray(), ByteReadResult.Success(1, reachedEoF: false));
        host.EnqueueByteReadResult("b"u8.ToArray(), ByteReadResult.Success(1, reachedEoF: false));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);
        host.EnqueueByteReadResult("partial"u8.ToArray(), ByteReadResult.Failure(7, error: new OperationError("read error\n"), reachedEoF: false));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        var exitCode = await CreateVerboseTool().ExecuteAsync(host, CancellationToken.None);

        Assert.Equal(2, exitCode);
        Assert.Collection(host.Appends,
            output =>
            {
                Assert.Equal(FileDescriptor.StdOut, output.Descriptor);
                Assert.Equal("1 141 142\n", Utf8Text.Decode(output.Content));
            },
            diagnostic =>
            {
                Assert.Equal(FileDescriptor.StdErr, diagnostic.Descriptor);
                Assert.Equal("cmp: /left: read error\n", Utf8Text.Decode(diagnostic.Content));
            });
        Assert.Equal([new FileDescriptor(4), new FileDescriptor(5)], host.ClosedDescriptors);
    }

    [Fact]
    public async Task Verbose_CancellationClosesInputsAfterStreamingDifferences()
    {
        var host = CreateQueuedHost();
        using var cancellation = new CancellationTokenSource();
        host.BeforeReadBytes = () =>
        {
            if (host.Appends.Count != 0)
                cancellation.Cancel();
        };
        host.EnqueueByteReadResult("a"u8.ToArray(), ByteReadResult.Success(1, reachedEoF: false));
        host.EnqueueByteReadResult("b"u8.ToArray(), ByteReadResult.Success(1, reachedEoF: false));
        host.EnqueueAppendResult(DescriptorWriteResult.Open);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => CreateVerboseTool().ExecuteAsync(host, cancellation.Token));

        Assert.Equal([new FileDescriptor(4), new FileDescriptor(5)], host.ClosedDescriptors);
    }

    private static Cmp CreateVerboseTool() => Assert.IsType<Cmp>(
        Cmp.TryParse(new CommandInvocation("cmp", [ShellValue.FromText("-l"), ShellValue.FromText("/left"), ShellValue.FromText("/right")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

    private static TestOperationVisitor CreateQueuedHost()
    {
        var host = new TestOperationVisitor([]) { RecordAppends = true };
        host.EnqueueOpenFileDescriptor(4);
        host.EnqueueOpenFileDescriptor(5);
        host.EnqueueCloseDescriptor();
        host.EnqueueCloseDescriptor();
        return host;
    }
}
