namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class RgSelectionTests
{
    [Theory]
    [InlineData("rg -g 'a?.txt' hello /work", "/work/ab.txt:hello")]
    [InlineData("rg -g '/work/*.txt' hello /", "/work/.hidden.txt:hello\n/work/ab.txt:hello\n/work/abc.txt:hello")]
    [InlineData("rg -g '/work/**/*.txt' hello /", "/work/.hidden.txt:hello\n/work/ab.txt:hello\n/work/abc.txt:hello\n/work/sub/a.txt:hello")]
    [InlineData("rg -g '!*.txt' -g ab.txt hello /work", "/work/ab.txt:hello")]
    [InlineData("rg -g ab.txt -g '!*.txt' hello /work", "")]
    [InlineData("cd /work; rg -g 'sub/*.txt' hello .", "./sub/a.txt:hello")]
    [InlineData("cd /work/sub; rg -g '../*.txt' hello ..", "../.hidden.txt:hello\n../ab.txt:hello\n../abc.txt:hello")]
    [InlineData("rg -g '!work/' hello /", "")]
    [InlineData("rg -g '!sub/' hello /work", "/work/ab.txt:hello\n/work/abc.txt:hello")]
    [InlineData("rg -g '!/sub/' hello /work", "/work/ab.txt:hello\n/work/abc.txt:hello\n/work/sub/a.txt:hello")]
    [InlineData("rg -g '!work/' -g 'work/sub/a.txt' hello /", "")]
    [InlineData("rg -g '!work/' -g ab.txt hello /", "")]
    [InlineData("rg -g '!work/' -g work -g 'work/sub/a.txt' hello /", "/work/sub/a.txt:hello")]
    [InlineData("rg -g '!work/**' -g 'work/ab.txt' hello /", "/work/ab.txt:hello")]
    [InlineData("rg -g '!**/sub/**' -g '**/sub/a.txt' hello /", "/work/sub/a.txt:hello")]
    [InlineData("rg -g '!*' -g 'work/**' hello /", "")]
    [InlineData("rg -g '!*' -g 'work/**/' -g ab.txt hello /", "")]
    [InlineData("rg -g 'unmatched/*.cs' hello /work/ab.txt", "/work/ab.txt:hello")]
    [InlineData("rg -g '*.txt' --files /work", "/work/.hidden.txt\n/work/ab.txt\n/work/abc.txt\n/work/sub/a.txt")]
    [InlineData("rg -g '!*.txt' -g ab.txt --files /work", "/work/ab.txt")]
    [InlineData("rg -g '!work/' -g work -g 'work/sub/a.txt' --files /", "/work/sub/a.txt")]
    [InlineData("rg -g '!work/**' -g 'work/ab.txt' --files /", "/work/ab.txt")]
    [InlineData("rg -g .hidden.txt hello /work", "/work/.hidden.txt:hello")]
    [InlineData("rg -g .private -g inside.txt hello /work", "/work/.private/inside.txt:hello")]
    [InlineData("rg -g '!*.txt' hello /work/.hidden.txt", "/work/.hidden.txt:hello")]
    public async Task SelectsPathsWithOrderedGlobs(string script, string expected)
    {
        var tree = EndToEndHarness.BuildTree([
            ("/work/ab.txt", "hello\n"), ("/work/abc.txt", "hello\n"),
            ("/work/sub/a.txt", "hello\n"), ("/work/.hidden.txt", "hello\n"),
            ("/work/.private/inside.txt", "hello\n")]);
        await using var result = await EndToEndHarness.RunScriptAsync(script, tree);

        Assert.Equal(expected.Length == 0 ? 1 : 0, result.ExitCode);
        Assert.Equal(expected.Split('\n', StringSplitOptions.RemoveEmptyEntries).Order(),
            result.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries).Order());
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("/literal/*a.txt", "/literal/*ba.txt:hello\n", 0)]
    [InlineData("/literal/[ab].txt", "", 1)]
    public async Task GlobTokensDoNotTreatFilenameCharactersAsSyntax(string pattern, string output, int status)
    {
        var tree = EndToEndHarness.BuildTree([("/literal/*ba.txt", "hello\n"), ("/literal/[a].txt", "hello\n")]);
        await using var result = await EndToEndHarness.RunScriptAsync($"rg -g '{pattern}' hello /", tree);
        Assert.Equal(status, result.ExitCode);
        Assert.Equal(output, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-u", "", 1)]
    [InlineData("-uu", "/.hidden.txt:hit\n", 0)]
    [InlineData("-u -u", "/.hidden.txt:hit\n", 0)]
    [InlineData("-uuEutf-8", "/.hidden.txt:hit\n", 0)]
    [InlineData("-uE utf-8 -u", "/.hidden.txt:hit\n", 0)]
    [InlineData("-uuM100", "/.hidden.txt:hit\n", 0)]
    [InlineData("-uug '*.txt'", "/.hidden.txt:hit\n", 0)]
    [InlineData("-uuu", "/.hidden.txt:hit\n/asset.png: binary file matches (found \"\\0\" byte around offset 4)\n", 0)]
    [InlineData("--binary", "/asset.png: binary file matches (found \"\\0\" byte around offset 4)\n", 0)]
    [InlineData("-a", "/asset.png:head\0hit\n", 0)]
    [InlineData("-a --binary", "/asset.png: binary file matches (found \"\\0\" byte around offset 4)\n", 0)]
    [InlineData("--binary -a", "/asset.png:head\0hit\n", 0)]
    [InlineData("--text --binary --text", "/asset.png:head\0hit\n", 0)]
    [InlineData("-a --binary -a", "/asset.png:head\0hit\n", 0)]
    [InlineData("-auuu", "/.hidden.txt:hit\n/asset.png: binary file matches (found \"\\0\" byte around offset 4)\n", 0)]
    [InlineData("-uuua", "/.hidden.txt:hit\n/asset.png:head\0hit\n", 0)]
    public async Task OrdersHiddenAndBinaryOptions(string options, string output, int status)
    {
        var tree = EndToEndHarness.BuildTree([("/.hidden.txt", "hit\n"), ("/asset.png", "head\0hit\n")]);
        await using var result = await EndToEndHarness.RunScriptAsync($"rg {options} hit /", tree);
        Assert.Equal(status, result.ExitCode);
        Assert.Equal(output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Order(),
            result.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries).Order());
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("", "/asset.png: binary file matches (found \"\\0\" byte around offset 4)\n")]
    [InlineData("-I", "binary file matches (found \"\\0\" byte around offset 4)\n")]
    [InlineData("-o", "/asset.png: binary file matches (found \"\\0\" byte around offset 4)\n")]
    [InlineData("-U", "/asset.png: binary file matches (found \"\\0\" byte around offset 4)\n")]
    [InlineData("-Uo", "/asset.png: binary file matches (found \"\\0\" byte around offset 4)\n")]
    [InlineData("-c", "/asset.png:2\n")]
    [InlineData("-co", "/asset.png:3\n")]
    [InlineData("-c -m1", "/asset.png:1\n")]
    [InlineData("-co -m1", "/asset.png:2\n")]
    [InlineData("-Uc", "/asset.png:2\n")]
    [InlineData("-l", "/asset.png\n")]
    [InlineData("-q", "")]
    public async Task BinarySearchesPreserveSummaryOptions(string options, string output)
    {
        var tree = EndToEndHarness.BuildTree([("/asset.png", "head\0hit hit\nhit\n")]);
        await using var result = await EndToEndHarness.RunScriptAsync($"rg {options} hit /asset.png", tree);
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(output, result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Theory]
    [InlineData("-uuuu")]
    [InlineData("-u -u -u -u")]
    [InlineData("-uuu -a -u")]
    public async Task RejectsExcessUnrestrictedFlags(string options)
    {
        await using var result = await EndToEndHarness.RunScriptAsync($"rg {options} hit /",
            EndToEndHarness.BuildTree([]));
        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Equal("rg: -u can only be repeated up to 3 times\n", result.StdErr);
    }

    [Theory]
    [InlineData("rg -g uuuu -g aaaa --files /", "/aaaa\n/uuuu\n", 0)]
    [InlineData("rg -g -uuu --files /", "/-uuu\n", 0)]
    [InlineData("rg -g-uuu --files /", "/-uuu\n", 0)]
    [InlineData("rg --glob -uuu --files /", "/-uuu\n", 0)]
    [InlineData("rg -f -uuu /aaaa", "/aaaa:-uuu\n", 0)]
    [InlineData("rg --file -uuu /aaaa", "/aaaa:-uuu\n", 0)]
    [InlineData("rg -- -uuu /aaaa", "/aaaa:-uuu\n", 0)]
    public async Task DoesNotInterpretOptionValuesAsModeFlags(string script, string output, int status)
    {
        var tree = EndToEndHarness.BuildTree([("/uuuu", "missing\n"), ("/aaaa", "-uuu\n"), ("/-uuu", "-uuu\n")]);
        await using var result = await EndToEndHarness.RunScriptAsync(script, tree);
        Assert.Equal(output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Order(),
            result.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries).Order());
        Assert.Equal(status, result.ExitCode);
        Assert.Empty(result.StdErr);
    }
}
