using System.Text;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tests.EndToEnd;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class XargsSizeTests
{
    [Theory]
    [InlineData("-s9 echo", "a b cc ddd", "a b\ncc\nddd\n")]
    [InlineData("-s7 --max-chars=10 echo", "é a é", "é a\né\n")]
    [InlineData("-s9 echo x", "a b c", "x a\nx b\nx c\n")]
    [InlineData("-s9 -n2 echo", "a aaa b", "a\naaa\nb\n")]
    [InlineData("-s9 -xx echo", "a aaa b", "a\naaa\nb\n")]
    [InlineData("-s9 -I% echo %", "ab\nabc", "ab\nabc\n")]
    [InlineData("-s9 -L1 echo", "a b\nc d\n", "a b\nc d\n")]
    [InlineData("-s9 echo abc", "", "abc\n")]
    public async Task ByteLimitsCountTheCommandAndEachTerminator(string command, string input, string expected)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "xargs " + command, EndToEndHarness.BuildTree([]), Encoding.UTF8.GetBytes(input));
        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal(expected, result.StdOut);
    }

    [Theory]
    [InlineData("-s4 -r echo", "", "", "cannot fit single argument")]
    [InlineData("-s9 echo", "a b c dddd", "a b\nc\n", "argument line too long")]
    [InlineData("-s9 --exit -n2 echo", "a b cc ddd", "a b\n", "argument list too long")]
    [InlineData("-s9 -L1 echo", "a b c", "", "argument list too long")]
    [InlineData("-s9 -I% echo %-%", "a\nab", "a-a\n", "argument list too long")]
    [InlineData("-s0 -s9 echo", "a", "", "should be >= 1")]
    public async Task OversizeBatchPreservesCompletedCommands(string command, string input, string prior, string error)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "xargs " + command, EndToEndHarness.BuildTree([]), Encoding.UTF8.GetBytes(input));
        Assert.Equal(1, result.ExitCode);
        Assert.Equal(prior, result.StdOut);
        Assert.Contains(error, result.StdErr);
    }

    [Fact]
    public async Task VerbosePrintsTheExpandedArgumentsBeforeEachLaunch()
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "xargs -tt --verbose -0 -n2 echo 2>&1", EndToEndHarness.BuildTree([]),
            "a b\0\0c'd\0*\0"u8.ToArray());
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("echo 'a b' ''\na b \necho \"c'd\" '*'\nc'd *\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task AFailedTraceStopsBeforeLaunching()
    {
        var host = new TestOperationVisitor([]);
        host.EnqueueByteReadResult("x"u8.ToArray(), ByteReadResult.Success(1, reachedEoF: true));
        host.EnqueueAppendResult(DescriptorWriteResult.WriteFailure);
        var tool = Assert.IsType<Xargs>(Xargs.TryParse(new CommandInvocation("xargs",
            [ShellValue.FromText("-t")], ShellPath.Root, [], null, null, null)));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.CommandNames);
    }
}
