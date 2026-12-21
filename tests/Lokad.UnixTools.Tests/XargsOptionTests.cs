using Engine = Lokad.Bash.Engine;
using System.Text;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.ContentAddr.Memory;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Files;
using Lokad.Bash.Syntax;
using Lokad.UnixTools.Tests.EndToEnd;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class XargsOptionTests
{
    [Theory]
    [InlineData("C09-replacement-empty", "xargs -I '' echo\n", "", 0, "", "")]
    [InlineData("C09-maxargs-zero", "xargs -n 0\n", "", 1, "", "xargs: value 0 for -n option should be >= 1\nTry 'xargs --help' for more information.\n")]
    [InlineData("C09-maxargs-positive-sign", "printf 'a b c' | xargs -n +2 echo\n", "", 0, "6120620A630A", "")]
    [InlineData("C09-maxargs-too-large", "xargs -n 2147483648 echo\n", "", 0, "0A", "")]
    [InlineData("C09-maxargs-first", "printf 'a\\nb\\n' | xargs -n2 -I '{}' sh -c 'printf \"<%s>\" \"$@\"' sh '{}'\n", "", 0, "3C613E3C623E", "xargs: warning: options --max-args and --replace/-I/-i are mutually exclusive, ignoring previous --max-args value\n")]
    [InlineData("C09-maxargs-last", "printf 'a\\nb\\n' | xargs -I '{}' -n2 sh -c 'printf \"<%s>\" \"$@\"' sh '{}'\n", "", 0, "3C7B7D3E3C613E3C623E", "xargs: warning: options --replace and --max-args/-n are mutually exclusive, ignoring previous --replace value\n")]
    [InlineData("C09-direct-max-long", "xargs -n 9223372036854775807 echo", "", 0, "0A", "")]
    [InlineData("C09-direct-max-overflow", "xargs -n 9223372036854775808 echo", "", 0, "0A", "")]
    [InlineData("C09-direct-empty-replace", "xargs -I '' sh -c 'printf \"<%s>\" \"$@\"' sh initial", "61610A62620A", 1, "", "xargs: command too long\n")]
    [InlineData("C09-direct-empty-replace-no-template", "xargs -I '' echo", "61610A", 0, "0A", "")]
    [InlineData("C09-direct-empty-replace-empty-template", "xargs -I '' echo ''", "61610A", 0, "61610A", "")]
    [InlineData("C09-direct-unsigned-max", "xargs -n 18446744073709551615 echo", "", 0, "0A", "")]
    [InlineData("C09-direct-unsigned-overflow", "xargs -n 18446744073709551616 echo", "", 0, "0A", "")]
    [InlineData("C09-number-leading-space", "printf 'a b c\\n' | xargs -n ' 2' echo\n", "", 0, "6120620A630A", "")]
    [InlineData("C09-number-trailing-space", "printf 'a b c\\n' | xargs -n '2 ' echo\n", "", 1, "", "xargs: invalid number \"2 \" for -n option\nTry 'xargs --help' for more information.\n")]
    [InlineData("C09-number-negative", "printf 'a b c\\n' | xargs -n -1 echo\n", "", 1, "", "xargs: value -1 for -n option should be >= 1\nTry 'xargs --help' for more information.\n")]
    [InlineData("C09-number-negative-overflow", "printf 'a b c\\n' | xargs -n -9999999999999999999999999 echo\n", "", 1, "", "xargs: value -9999999999999999999999999 for -n option should be >= 1\nTry 'xargs --help' for more information.\n")]
    [InlineData("C09-number-plus-only", "printf 'a b c\\n' | xargs -n + echo\n", "", 1, "", "xargs: invalid number \"+\" for -n option\nTry 'xargs --help' for more information.\n")]
    [InlineData("C09-number-huge", "printf 'a b c\\n' | xargs -n 99999999999999999999999999999999999 echo\n", "", 0, "61206220630A", "")]
    [InlineData("C09-number-suffix", "printf 'a b c\\n' | xargs -n 2k echo\n", "", 1, "", "xargs: invalid number \"2k\" for -n option\nTry 'xargs --help' for more information.\n")]
    [InlineData("C09-number-trailing-overflow-garbage", "printf 'a b c\\n' | xargs -n 999999999999999999999x echo\n", "", 1, "", "xargs: invalid number \"999999999999999999999x\" for -n option\nTry 'xargs --help' for more information.\n")]
    [InlineData("C09-number-negative-zero", "printf 'a b c\\n' | xargs -n -0 echo\n", "", 1, "", "xargs: value -0 for -n option should be >= 1\nTry 'xargs --help' for more information.\n")]
    [InlineData("C09-option-n1-before-I", "printf 'a\\nb\\n' | xargs -n1 -I '{}' echo '{}'\n", "", 0, "610A620A", "xargs: warning: options --max-args and --replace/-I/-i are mutually exclusive, ignoring previous --max-args value\n")]
    [InlineData("C09-option-I-before-n1", "printf 'a\\nb\\n' | xargs -I '{}' -n1 echo '{}'\n", "", 0, "610A620A", "")]
    [InlineData("C09-option-long-empty", "xargs --max-args=\n", "", 1, "", "xargs: invalid number \"\" for -n option\nTry 'xargs --help' for more information.\n")]
    // Keep the recorded scripts and oracles; source decoding and raw-byte argv have separate owners.
    public async Task Evaluation_MatchesRecordedGnuBehavior(
        string caseId, string script, string inputHex, int exitCode, string outputHex, string error)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            script, EndToEndHarness.BuildTree([]), Convert.FromHexString(inputHex));

        Assert.True(result.ExitCode == exitCode, $"{caseId}: expected {exitCode}, got {result.ExitCode}");
        Assert.Equal(Convert.FromHexString(outputHex), result.Host.StandardOutput.Content.ToArray());
        Assert.Equal(Encoding.UTF8.GetBytes(error), result.Host.StandardError.Content.ToArray());
    }


    [Theory]
    [InlineData("--help")]
    [InlineData("-n2", "-I{}")]
    public async Task HelpOrWarning_StopsOnAppendFailure(params string[] arguments)
    {
        var invocation = new CommandInvocation("xargs", arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
        var tool = Assert.IsType<Xargs>(Xargs.TryParse(invocation));
        var host = new TestOperationVisitor([]);
        host.EnqueueAppendResult(DescriptorWriteResult.Failure(new OperationError("Write failed\n")));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
    }

    [Fact]
    public async Task EmptyReplacement_RejectsNonadvancingTemplate()
    {
        // GNU MSYS hangs on this combination; the bounded engine must fail, not reproduce that loop.
        await using var result = await EndToEndHarness.RunScriptAsync(
            "xargs -0 -I '' printf '<%s>' item", EndToEndHarness.BuildTree([]), new byte[] { 0 });

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Equal("xargs: command too long\n", result.StdErr);
    }

    [Theory]
    [InlineData("\f2")]
    [InlineData("\r2")]
    [InlineData("\v2")]
    [InlineData("\t\n +2")]
    public async Task Count_AcceptsLeadingCWhitespace(string count)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("a b c");
        var tool = Assert.IsType<Xargs>(Xargs.TryParse(new CommandInvocation("xargs", [ShellValue.FromText("-n"), ShellValue.FromText(count), ShellValue.FromText("echo")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(2, host.CommandInvocations.Count);
        Assert.Equal(["a", "b"], host.CommandInvocations[0].Arguments.Select(argument => argument.ToUtf8String()));
        Assert.Equal(["c"], host.CommandInvocations[1].Arguments.Select(argument => argument.ToUtf8String()));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("999999999999999999999x")]
    [InlineData("٢")]
    [InlineData("\u00a02")]
    [InlineData("2\n")]
    public async Task Count_RejectsInvalidSpellingBeforeReading(string count)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsAssignableFrom<IShellTool>(Xargs.TryParse(
            new CommandInvocation("xargs", [ShellValue.FromText("-n"), ShellValue.FromText(count), ShellValue.FromText("echo")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(0, host.ReadCallCount);
        Assert.Empty(host.CommandInvocations);
        Assert.Equal($"xargs: invalid number \"{count}\" for -n option\nTry 'xargs --help' for more information.\n",
            host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-I", "xargs: option requires an argument -- 'I'\n")]
    [InlineData("-n", "xargs: option requires an argument -- 'n'\n")]
    [InlineData("-n=2", "xargs: invalid number \"=2\" for -n option\n")]
    [InlineData("--max-args", "xargs: option '--max-args' requires an argument\n")]
    [InlineData("--null=yes", "xargs: option '--null' doesn't allow an argument\n")]
    [InlineData("--help=yes", "xargs: option '--help' doesn't allow an argument\n")]
    [InlineData("--no-run-if-empty=yes", "xargs: option '--no-run-if-empty' doesn't allow an argument\n")]
    [InlineData("--unknown=value", "xargs: unrecognized option '--unknown=value'\n")]
    public async Task OptionErrors_DoNotReadOrLaunch(string argument, string error)
    {
        var host = new MockFileSystem();
        var tool = Assert.IsAssignableFrom<IShellTool>(Xargs.TryParse(
            new CommandInvocation("xargs", [ShellValue.FromText(argument)], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(0, host.ReadCallCount);
        Assert.Empty(host.CommandInvocations);
        Assert.Equal(error + "Try 'xargs --help' for more information.\n", host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-rn2")]
    [InlineData("--max-args=2")]
    public async Task Options_StopAtCommandAndKeepItsOptions(string option)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("a b c");
        var tool = Assert.IsType<Xargs>(Xargs.TryParse(
            new CommandInvocation("xargs", [ShellValue.FromText(option), ShellValue.FromText("echo"), ShellValue.FromText("-n")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(2, host.CommandInvocations.Count);
        Assert.Equal(["-n", "a", "b"], host.CommandInvocations[0].Arguments.Select(argument => argument.ToUtf8String()));
        Assert.Equal(["-n", "c"], host.CommandInvocations[1].Arguments.Select(argument => argument.ToUtf8String()));
    }

    [Fact]
    public async Task Warning_PrecedesLaterOptionError()
    {
        var host = new MockFileSystem();
        var tool = Assert.IsAssignableFrom<IShellTool>(Xargs.TryParse(
            new CommandInvocation("xargs", [ShellValue.FromText("-n2"), ShellValue.FromText("-I{}"), ShellValue.FromText("-z")], currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(1, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(0, host.ReadCallCount);
        Assert.Empty(host.CommandInvocations);
        Assert.Equal(
            "xargs: warning: options --max-args and --replace/-I/-i are mutually exclusive, ignoring previous --max-args value\n" +
            "xargs: invalid option -- 'z'\nTry 'xargs --help' for more information.\n",
            host.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-é", "C3", false)]
    [InlineData("-$'\\377'", "FF", false)]
    [InlineData("-$'\\377'", "FF", true)]
    public async Task UnknownShortOption_PreservesBytesAndPriorWarnings(string option, string byteHex, bool withWarning)
    {
        var host = new BasicShellHost(EndToEndHarness.BuildTree([]), StandardShellTools.Registry, store: new MemoryStore(), ShellCaptureLimits.Standard, new Lokad.UnixTools.Hosting.Memory.MemoryGovernor(TestMemoryBudget.DefaultBytes));
        var evaluation = new global::Lokad.Bash.Evaluation.Evaluation(Parser.Parse("xargs " + (withWarning ? "-n2 -I{} " : "") + option));

        await new Engine().RunAsync(evaluation, host.ForBash(), CancellationToken.None);

        var warning = withWarning
            ? "xargs: warning: options --max-args and --replace/-I/-i are mutually exclusive, ignoring previous --max-args value\n"
            : "";
        byte[] expected = [.. Encoding.UTF8.GetBytes(warning), .. "xargs: invalid option -- '"u8,
            .. Convert.FromHexString(byteHex), .. "'\nTry 'xargs --help' for more information.\n"u8];
        Assert.Equal(1, evaluation.LastExitCode);
        Assert.Empty(host.StandardOutput.Content.ToArray());
        Assert.Equal(expected, host.StandardError.Content.ToArray());
    }
}
