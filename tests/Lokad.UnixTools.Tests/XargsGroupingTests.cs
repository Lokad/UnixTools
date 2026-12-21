using System.Text;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Tests.EndToEnd;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class XargsGroupingTests
{
    [Theory]
    [InlineData("-L1", "a b\n\nc d \n\ne\nf", "a b\nc d e\nf\n")]
    [InlineData("-L1 --max-lines=2", "a b\n\nc d\t\ne\nf", "a b c d e\nf\n")]
    [InlineData("--max-lines", "a b\nc d", "a b\nc d\n")]
    [InlineData("-l2", "a\nb\nc\n", "a b\nc\n")]
    [InlineData("-L1", "''\n'a '\nb\\ \nc\n", "\na \nb  c\n")]
    [InlineData("-L1", "'a b' c\\\nd\ne f\n", "a b c\nd\ne f\n")]
    [InlineData("-L2 -0", "a\nb\0c\0d\0", "a\nb c\nd\n")]
    [InlineData("-d, -L 1", "a b,c,d", "a b\nc\nd\n")]
    [InlineData("-L1 --max-procs=1 -P1", "a b\nc d", "a b\nc d\n")]
    public async Task LogicalLinesGroupCompleteInputItems(string options, string input, string expected)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "xargs " + options + " echo", EndToEndHarness.BuildTree([]), Encoding.UTF8.GetBytes(input));
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-n1 -L1", "a b\nc\n", "--max-args", "-L")]
    [InlineData("-L1 -n1", "a\nb\nc\n", "--max-lines", "--max-args/-n")]
    [InlineData("-L2 -I@ echo @", "a b\nc\n", "--max-lines", "--replace/-I/-i")]
    [InlineData("-I@ --max-lines=2 echo @", "@ a b c\n", "--replace", "--max-lines/-l")]
    public async Task OnlyTheLastGroupingRuleApplies(string options, string expected, string prior, string next)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "xargs " + options, EndToEndHarness.BuildTree([]), "a b\nc\n"u8.ToArray());
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Equal($"xargs: warning: options {prior} and {next} are mutually exclusive, ignoring previous {prior} value\n",
            result.StdErr);
    }

    [Theory]
    [InlineData("-L0", "-L1")]
    [InlineData("--max-lines=bad", "-n1")]
    [InlineData("-P2")]
    public async Task InvalidLimitsOrParallelDispatchFailBeforeReading(params string[] args)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsType<Error>(Xargs.TryParse(new CommandInvocation("xargs",
            args.Select(ShellValue.FromText).ToArray(), ShellPath.Root, [], null, null, null)));
        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.CommandInvocations);
        Assert.Equal(0, host.ReadCallCount);
    }
}
