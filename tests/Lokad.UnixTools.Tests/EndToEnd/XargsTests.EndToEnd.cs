using System.Text;

namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class XargsTestsEndToEnd
{
    [Fact]
    public async Task Xargs_LimitDiagnosticUsesRedirectedStderr()
    {
        var tree = EndToEndHarness.BuildTree([]);
        var input = new byte[65537];

        await using var result = await EndToEndHarness.RunScriptAsync("xargs -0 echo 2>/errors", tree, input);

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Empty(result.StdErr);
        Assert.Equal("xargs: input exceeds the 65536-item limit\n", await EndToEndHarness.ReadFileAsync(result.Host, "/errors"));
    }

    [Theory]
    [InlineData("xargs -n 1 echo", "a\rb\rc\r\n")]
    [InlineData("xargs -I '{}' echo '[{}]'", "[a\rb\rc\r]\n")]
    public async Task Xargs_PreservesCarriageReturns(string command, string expected)
    {
        var tree = EndToEndHarness.BuildTree([]);
        await using var result = await EndToEndHarness.RunScriptAsync(command, tree, Encoding.UTF8.GetBytes("a\rb\rc\r\n"));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task Xargs_GeneratedCommandInheritsLogicalDescriptors()
    {
        var tree = EndToEndHarness.BuildTree([]);
        const string script =
            "exec 9> /other; exec 3> /out; " +
            "echo item | xargs sh -c 'echo child >&3'; " +
            "exec 3>&-; exec 9>&-; echo out:; cat /out; echo other:; cat /other";

        await using var result = await EndToEndHarness.RunScriptAsync(script, tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("out:\nchild\nother:\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Xargs_BlankSeparatedInputHonorsQuotesAndBackslashes()
    {
        var tree = EndToEndHarness.BuildTree([]);
        var input = Encoding.UTF8.GetBytes(
            "/root/alpha '/root/two words' \"/root/three words\" /root/four\\ five\n");

        await using var result = await EndToEndHarness.RunScriptAsync("xargs basename -a", tree, input);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("alpha\ntwo words\nthree words\nfour five\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Xargs_NullSeparatedInputPreservesSpaces()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/root/two words.txt", "two\n"),
            ("/root/three words.txt", "three\n")
        ]);
        var input = Encoding.UTF8.GetBytes("/root/two words.txt\0/root/three words.txt\0");

        await using var result = await EndToEndHarness.RunScriptAsync("xargs -0 cat", tree, input);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("two\nthree\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Theory]
    [InlineData("-d '\\n'")]
    [InlineData("-d'\\n'")]
    [InlineData("--delimiter '\\n'")]
    [InlineData("--delimiter='\\n'")]
    [InlineData("-rd'\\n'")]
    public async Task Xargs_NewlineDelimiterReadsFileList(string option)
    {
        var tree = EndToEndHarness.BuildTree([
            ("/two words.txt", "two\n"),
            ("/owner's.txt", "owner\n"),
            ("/files", "/two words.txt\n/owner's.txt\n")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync($"xargs {option} cat < /files", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("two\nowner\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-d, -I{}")]
    [InlineData("-I{} --delimiter=,")]
    public async Task Xargs_ReplacementHonorsExplicitDelimiter(string options)
    {
        var tree = EndToEndHarness.BuildTree([]);
        var input = Encoding.UTF8.GetBytes(", a'b,,c\n d,");

        await using var result = await EndToEndHarness.RunScriptAsync($"xargs {options} echo '[{{}}]'", tree, input);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("[]\n[ a'b]\n[]\n[c\n d]\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task Xargs_InsertReplacesTokenForEachInputLine()
    {
        var tree = EndToEndHarness.BuildTree([]);
        var input = Encoding.UTF8.GetBytes("alpha\ntwo words\n");

        await using var result = await EndToEndHarness.RunScriptAsync("xargs -I '{}' echo 'item={}'", tree, input);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("item=alpha\nitem=two words\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Xargs_InsertAllowsAttachedReplacementString()
    {
        var tree = EndToEndHarness.BuildTree([]);
        var input = Encoding.UTF8.GetBytes("alpha\nbeta\n");

        await using var result = await EndToEndHarness.RunScriptAsync("xargs -I{} echo 'pre-{}-post'", tree, input);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("pre-alpha-post\npre-beta-post\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Xargs_InsertHonorsNullSeparatedInput()
    {
        var tree = EndToEndHarness.BuildTree([]);
        var input = Encoding.UTF8.GetBytes("two words\0three words\0");

        await using var result = await EndToEndHarness.RunScriptAsync("xargs -0 -I '{}' echo '[{}]'", tree, input);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("[two words]\n[three words]\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Theory]
    [InlineData("--replace")]
    [InlineData("-i")]
    public async Task Xargs_ReplaceAliasDefaultsToBraces(string option)
    {
        var tree = EndToEndHarness.BuildTree([]);
        var input = Encoding.UTF8.GetBytes("alpha\n");

        await using var result = await EndToEndHarness.RunScriptAsync($"xargs {option} echo '/{{}}'", tree, input);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("/alpha\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Theory]
    [InlineData("-n 2")]
    [InlineData("--max-args=2")]
    [InlineData("--max-args 2")]
    public async Task Xargs_MaxArgsBatchesInputInOrder(string option)
    {
        var tree = EndToEndHarness.BuildTree([]);
        var input = Encoding.UTF8.GetBytes("a b c d e\n");

        await using var result = await EndToEndHarness.RunScriptAsync($"xargs {option} echo batch", tree, input);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("batch a b\nbatch c d\nbatch e\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-d,")]
    public async Task Xargs_NoRunIfEmptySkipsCommand(string option)
    {
        var tree = EndToEndHarness.BuildTree([]);

        await using var result = await EndToEndHarness.RunScriptAsync($"xargs {option} -r echo should-not-run", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-d,")]
    public async Task Xargs_EmptyInputRunsCommandByDefault(string option)
    {
        var tree = EndToEndHarness.BuildTree([]);

        await using var result = await EndToEndHarness.RunScriptAsync($"xargs {option} echo prefix", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("prefix\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Xargs_PropagatesGeneratedCommandFailure()
    {
        var tree = EndToEndHarness.BuildTree([]);
        var input = Encoding.UTF8.GetBytes("/missing.txt\n");

        await using var result = await EndToEndHarness.RunScriptAsync("xargs cat", tree, input);

        Assert.Equal(123, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal("cat: /missing.txt: No such file or directory\n", result.StdErr);
    }

    [Fact]
    public async Task Xargs_InvalidOptionFails()
    {
        var tree = EndToEndHarness.BuildTree([]);

        await using var result = await EndToEndHarness.RunScriptAsync("xargs -z echo", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal("xargs: invalid option -- 'z'\nTry 'xargs --help' for more information.\n", result.StdErr);
    }

    [Fact]
    public async Task Xargs_UnmatchedQuoteFails()
    {
        var tree = EndToEndHarness.BuildTree([]);
        var input = Encoding.UTF8.GetBytes("'unterminated\n");

        await using var result = await EndToEndHarness.RunScriptAsync("xargs echo", tree, input);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal("xargs: unmatched single quote; by default quotes are special to xargs unless you use the -0 option\n", result.StdErr);
    }

    [Fact]
    public async Task Xargs_HelpPrintsUsage()
    {
        var tree = EndToEndHarness.BuildTree([]);

        await using var result = await EndToEndHarness.RunScriptAsync("xargs --help", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Usage: xargs", result.StdOut);
        Assert.Contains("--null", result.StdOut);
        Assert.Contains("--delimiter", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Xargs_ShortHelpIsRejected()
    {
        var tree = EndToEndHarness.BuildTree([]);

        await using var result = await EndToEndHarness.RunScriptAsync("xargs -h", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal("xargs: invalid option -- 'h'\nTry 'xargs --help' for more information.\n", result.StdErr);
    }
}
