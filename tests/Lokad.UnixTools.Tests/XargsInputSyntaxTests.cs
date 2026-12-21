using System.Text;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.Bash.Evaluation;
using Lokad.UnixTools.Tests.EndToEnd;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed class XargsInputSyntaxTests
{
    [Theory]
    [InlineData("C09-replace-quotes", "printf \"'two words'\\n\" | xargs -I '{}' sh -c 'printf \"<%s>\" \"$@\"' sh '{}'\n", "", 0, "3C74776F20776F7264733E", "")]
    [InlineData("C09-replace-whitespace", "printf ' \\talpha beta  \\n\\n  \\n' | xargs -I '{}' sh -c 'printf \"<%s>\" \"$@\"' sh '{}'\n", "", 0, "3C616C706861206265746120203E", "")]
    [InlineData("C09-replace-escape", "printf 'a\\\\ b\\n' | xargs -I '{}' sh -c 'printf \"<%s>\" \"$@\"' sh '{}'\n", "", 0, "3C6120623E", "")]
    [InlineData("C09-quote-newline", "printf \"'a\\nb'\\n\" | xargs sh -c 'printf \"<%s>\" \"$@\"' sh\n", "", 1, "", "xargs: unmatched single quote; by default quotes are special to xargs unless you use the -0 option\n")]
    [InlineData("C09-trailing-backslash", "printf 'ab\\\\' | xargs sh -c 'printf \"<%s>\" \"$@\"' sh\n", "", 0, "3C61623E", "")]
    [InlineData("C09-empty-quotes", "printf '\"\" \\047\\047\\n' | xargs sh -c 'printf \"<%s>\" \"$@\"' sh\n", "", 0, "3C3E3C3E", "")]
    [InlineData("C09-syntax-error-after-batch", "printf \"a b 'bad\\n\" | xargs -n1 sh -c 'printf \"<%s>\" \"$@\"' sh\n", "", 1, "3C613E3C623E", "xargs: unmatched single quote; by default quotes are special to xargs unless you use the -0 option\n")]
    [InlineData("C09-syntax-error-pending-batch", "printf \"a b 'bad\\n\" | xargs sh -c 'printf \"<%s>\" \"$@\"' sh\n", "", 1, "3C613E3C623E", "xargs: unmatched single quote; by default quotes are special to xargs unless you use the -0 option\n")]
    [InlineData("C09-direct-doublequote-backslash", "xargs sh -c 'printf \"<%s>\" \"$@\"' sh", "22615C62220A", 0, "3C615C623E", "")]
    [InlineData("C09-direct-escaped-newline", "xargs -I '{}' sh -c 'printf \"<%s>\" \"$@\"' sh '{}'", "615C0A620A", 0, "3C610A623E", "")]
    [InlineData("C09-direct-backslash-before-quote", "xargs sh -c 'printf \"<%s>\" \"$@\"' sh", "22615C2262220A", 1, "", "xargs: unmatched double quote; by default quotes are special to xargs unless you use the -0 option\n")]
    [InlineData("C09-trailing-only-backslash", "printf '\\\\' | xargs -r sh -c 'printf \"<%s>\" \"$@\"' sh\n", "", 0, "", "")]
    [InlineData("C09-invalid-input-no-items", "printf \"'bad\\n\" | xargs echo prefix\n", "", 1, "", "xargs: unmatched single quote; by default quotes are special to xargs unless you use the -0 option\n")]
    // Hosted sh supplies printf; GNU-equivalent fixture mappings retain the recorded item/argv cases.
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
    [InlineData(false)]
    [InlineData(true)]
    public async Task NullModePreservesLiteralSyntaxAndEmptyItems(bool replacement)
    {
        string[] items = [" 'a\\b'\r\n", "", "last\\"];
        var host = new MockFileSystem();
        host.SetStandardInput(string.Join('\0', items));
        string[] arguments = replacement ? ["-0", "-I", "{}", "echo", "<{}>"] : ["-0", "echo"];
        var tool = Assert.IsType<Xargs>(Xargs.TryParse(new CommandInvocation("xargs", arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null)));

        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Empty(host.GetOutput(FileDescriptor.StdErr));
        if (replacement)
            Assert.Equal(items.Select(item => "<" + item + ">"),
                host.CommandInvocations.Select(command => Assert.Single(command.Arguments)).Select(argument => argument.ToUtf8String()));
        else
            Assert.Equal(items, Assert.Single(host.CommandInvocations).Arguments.Select(argument => argument.ToUtf8String()));
    }
}
