namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class TextInputTestsEndToEnd
{
    [Theory]
    [InlineData("printf 'a\\nb\\n' | cat -", "a\nb\n", "")]
    [InlineData("printf 'a\\nb\\n' | wc -l -", "2 -\n", "")]
    [InlineData("printf 'a\\nb\\n' | nl -ba -", "     1\ta\n     2\tb\n", "")]
    [InlineData("printf 'a\\na\\nb\\n' | uniq -", "a\nb\n", "")]
    [InlineData("printf input | cat - -", "input", "")]
    [InlineData("printf 'a\\n' | wc -l - -", "      1 -\n      0 -\n      1 total\n", "")]
    [InlineData("printf input | cat /dev/null - /dev/null", "input", "")]
    [InlineData("printf file > ./-; printf input | cat ./- -", "fileinput", "")]
    [InlineData("printf input | cat absent-input -; printf '<%s>' \"$?\"", "input<1>", "cat: absent-input: No such file or directory\n")]
    [InlineData("cat 0>/dev/null; printf '<%s>' \"$?\"", "<1>", "cat: -: Bad file descriptor\n")]
    [InlineData("cat - - 0>/dev/null; printf '<%s>' \"$?\"", "<1>", "cat: -: Bad file descriptor\ncat: -: Bad file descriptor\n")]
    [InlineData("cat 0>/dev/null 2>&1; printf '<%s>' \"$?\"", "cat: -: Bad file descriptor\n<1>", "")]
    [InlineData("cat 0>/dev/null 2>&-; printf '<%s>' \"$?\"", "<1>", "")]
    [InlineData("cat - </dev/null; printf '<%s>' \"$?\"", "<0>", "")]
    [InlineData("printf first > before; printf second > after; cat before - after 0>/dev/null; printf '<%s>' \"$?\"", "firstsecond<1>", "cat: -: Bad file descriptor\n")]
    public async Task StdinOperandsAndFailureContinuation(string script, string output, string error)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([]));
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(output, result.StdOut);
        Assert.Equal(error, result.StdErr);
    }

    [Theory]
    [InlineData("cat", "a\nb\n")]
    [InlineData("wc -l", "      2 -\n      2 total\n")]
    [InlineData("nl", "     1\ta\n     2\tb\n")]
    public async Task OpenFailureWithUnwritableStderrStillProcessesStdin(string command, string output)
    {
        foreach (var redirection in new[] { "2>&-", "2>&0" })
        {
            await using var result = await EndToEndHarness.RunScriptAsync(
                $"printf 'a\\nb\\n' | {command} absent-input - {redirection}", EndToEndHarness.BuildTree([]));
            Assert.Equal(1, result.ExitCode);
            Assert.Equal(output, result.StdOut);
            Assert.Equal("", result.StdErr);
        }
    }
}
