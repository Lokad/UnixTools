using Lokad.UnixTools.Hosting.Memory;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Tree;

namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class SedTestsEndToEnd
{
    [Fact]
    public async Task Sed_JoinsAndRewritesMultilineInputFromAPipe()
    {
        var tree = EndToEndHarness.BuildTree([]);

        await using var result = await EndToEndHarness.RunScriptAsync(
            "printf 'alpha>>>\\ntext <<<beta\\n' | sed ':a;N;$!ba;s/>>>\\ntext <<</\\n/g'", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("alpha\nbeta\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task Sed_SubstitutesFirstMatch()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "foo bar\nfoo\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("sed 's/foo/baz/' /file.txt", tree);

        Assert.Equal("baz bar\nbaz\n", result.StdOut);
    }

    [Fact]
    public async Task Sed_SubstitutesGlobally()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "foo foo\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("sed 's/foo/bar/g' /file.txt", tree);

        Assert.Equal("bar bar\n", result.StdOut);
    }

    [Fact]
    public async Task Sed_SubstitutionLimitUsesRedirectedStderr()
    {
        var script = string.Join(';', Enumerable.Repeat("s/.*/&&/", 25));
        var tree = EndToEndHarness.BuildTree([("/file.txt", "x\n"), ("/script.sed", script)]);

        await using var host = new BasicShellHost(tree, StandardShellTools.Registry, new MemoryStore(),
            ShellCaptureLimits.Standard, new MemoryGovernor(16L * 1024 * 1024));
        await using var result = await EndToEndHarness.RunScriptAsync("sed -n -f /script.sed /file.txt 2>/errors", host);
        var errors = await EndToEndHarness.ReadFileAsync(result.Host, "/errors");

        Assert.Equal(2, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Empty(result.StdErr);
        Assert.Equal("sed: shared memory budget exhausted\n", errors);
    }

    [Fact]
    public async Task Sed_InsertAndSubstitutionPrintCompose()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "cat\nother\n")]);

        await using var inserted = await EndToEndHarness.RunScriptAsync("sed '2i inserted' /file.txt", tree);
        await using var printed = await EndToEndHarness.RunScriptAsync("sed -n 's/cat/dog/p' /file.txt", tree);

        Assert.Equal("cat\ninserted\nother\n", inserted.StdOut);
        Assert.Equal("dog\n", printed.StdOut);
        Assert.Equal(0, inserted.ExitCode);
        Assert.Equal(0, printed.ExitCode);
        Assert.Equal(string.Empty, inserted.StdErr);
        Assert.Equal(string.Empty, printed.StdErr);
    }

    [Fact]
    public async Task Sed_InsertPreservesTrailingWhitespace()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "one\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("sed '1i inserted  ' /file.txt", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("inserted  \none\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Sed_PrintRangeWithSuppress()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "a\nb\nc\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("sed -n '1,2p' /file.txt", tree);

        Assert.Equal("a\nb\n", result.StdOut);
    }

    [Fact]
    public async Task Sed_ListRangeWithSuppress()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "a\tb\nc\nd\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("sed -n '1,2l' /file.txt", tree);

        Assert.Equal("a\\tb$\nc$\n", result.StdOut);
    }

    [Fact]
    public async Task Sed_ListAddressedBlockWithSuppress()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "a\tb\nc\nd\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("sed -n '1,2{l;}' /file.txt", tree);

        Assert.Equal("a\\tb$\nc$\n", result.StdOut);
    }

    [Fact]
    public async Task Sed_DollarAddressAndNegation()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/a.txt", "a1\na2\n"),
            ("/b.txt", "b1\nb2\n"),
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("sed -n '$!p' /a.txt /b.txt", tree);

        Assert.Equal("a1\na2\nb1\n", result.StdOut);
    }

    [Fact]
    public async Task Sed_SilentQuitUsesExitCode()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "a\nb\nc\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("sed '2Q7' /file.txt", tree);

        Assert.Equal(7, result.ExitCode);
        Assert.Equal("a\n", result.StdOut);
    }

    [Fact]
    public async Task Sed_LongAliasesAndScriptFile()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/script.sed", "1p\n$p\n"),
            ("/file.txt", "a\nb\nc\n"),
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync("sed --quiet --file=/script.sed /file.txt", tree);

        Assert.Equal("a\nc\n", result.StdOut);
    }

    [Fact]
    public async Task Sed_InPlaceAttachedSuffixCreatesBackup()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "a\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("sed -i.bak 's/a/b/' /file.txt", tree, new MemoryStore());

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("b\n", await EndToEndHarness.ReadFileAsync(result.Host, "/file.txt"));
        Assert.Equal("a\n", await EndToEndHarness.ReadFileAsync(result.Host, "/file.txt.bak"));
    }

    [Fact]
    public async Task Sed_RegexpExtendedLongAlias()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "foofoo\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("sed --regexp-extended 's/(foo)+/bar/' /file.txt", tree);

        Assert.Equal("bar\n", result.StdOut);
    }

    [Fact]
    public async Task Sed_UsesExplicitScripts()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "a\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("sed -n -e 's/a/b/' -e p /file.txt", tree);

        Assert.Equal("b\n", result.StdOut);
    }

    [Fact]
    public async Task Sed_SubstitutionAllowsSemicolons()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "plusSign: nonzero}\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync(
            "sed '1s/plusSign: nonzero}/plusSign: nonzero ; textColor: #(color)}/;1s/color/mainColor/' /file.txt",
            tree);

        Assert.Equal("plusSign: nonzero ; textColor: #(mainColor)}\n", result.StdOut);
    }

    [Fact]
    public async Task Sed_AppendAndChangeCommands()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "first\nsecond\nthird\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("sed -e '1a inserted' -e '2c\\changed' /file.txt", tree);

        Assert.Equal("first\ninserted\nchanged\nthird\n", result.StdOut);
    }

    [Fact]
    public async Task Sed_AppendKeepsSemicolonTextAndChangeRangeEmitsOnce()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "first\nsecond\nthird\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("sed -e '1a inserted;2p' -e '2,3c\\changed' /file.txt", tree);

        Assert.Equal("first\ninserted;2p\nchanged\n", result.StdOut);
    }

    [Fact]
    public async Task Sed_HelpWorksInPipelines()
    {
        var tree = EndToEndHarness.BuildTree([]);

        await using var result = await EndToEndHarness.RunScriptAsync("sed --help | head -n 1", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("Usage: sed [OPTION]... SCRIPT [FILE]...\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Sed_PrintRegexAddress()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "keep\nmatch this\nskip\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("sed -n '/match/p' /file.txt", tree);

        Assert.Equal("match this\n", result.StdOut);
    }

    [Fact]
    public async Task Sed_PrintMixedRangeFromLineToRegex()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "a\nb\nstop\nc\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("sed -n '2,/stop/p' /file.txt", tree);

        Assert.Equal("b\nstop\n", result.StdOut);
    }

    [Fact]
    public async Task Sed_PrintMixedRangeFromRegexToLine()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "a\nmark\nc\nd\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("sed -n '/mark/,3p' /file.txt", tree);

        Assert.Equal("mark\nc\n", result.StdOut);
    }

    [Fact]
    public async Task Sed_DeleteMixedRangeFromLineToRegex()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "keep\nstart\nmiddle\nend\nkeep2\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("sed '2,/end/d' /file.txt", tree);

        Assert.Equal("keep\nkeep2\n", result.StdOut);
    }

    [Fact]
    public async Task Sed_DeleteMixedRangeFromRegexToLine()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "keep\nstart\nmiddle\nend\nkeep2\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("sed '/start/,4d' /file.txt", tree);

        Assert.Equal("keep\nkeep2\n", result.StdOut);
    }

    [Fact]
    public async Task Sed_SupportsInPlaceOption()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "a\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync("sed -i 's/a/b/' /file.txt", tree, new MemoryStore());

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
        Assert.Equal("b\n", await EndToEndHarness.ReadFileAsync(result.Host, "/file.txt"));
    }

    [Fact]
    public async Task Sed_AlternateRegexAddressEditsImportInPlace()
    {
        const string original = "import \"/modules/shared\" as S\n"
            + "schema S.ExampleRows\nkeep\n";
        var tree = EndToEndHarness.BuildTree([("/file.txt", original)]);

        await using var result = await EndToEndHarness.RunScriptAsync(
            """sed -i.bak '\|import "/modules/shared" as S|d; s/schema S\.ExampleRows/schema ExampleRows/' /file.txt""",
            tree, new MemoryStore());

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Empty(result.StdErr);
        Assert.Equal("schema ExampleRows\nkeep\n",
            await EndToEndHarness.ReadFileAsync(result.Host, "/file.txt"));
        Assert.Equal(original, await EndToEndHarness.ReadFileAsync(result.Host, "/file.txt.bak"));
    }

    [Fact]
    public async Task Sed_DelimitersInsideBracketExpressionsWithExtendedRegex()
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "path|other\npath\nother\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync(
            """sed -E -i '\|^(path\|other)[|]|d' /file.txt""", tree, new MemoryStore());

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Empty(result.StdErr);
        Assert.Equal("path\nother\n", await EndToEndHarness.ReadFileAsync(result.Host, "/file.txt"));
    }

    [Theory]
    [InlineData("sed -i '/[[:punct:]\\s]/d' /file.txt", "s\n \n", " \n")]
    [InlineData("sed -E -i '/[[:punct:]\\s]/d' /file.txt", "s\n \n", " \n")]
    [InlineData("sed -i '/[[:punct:]\\d]/d' /file.txt", "d\n5\n", "5\n")]
    [InlineData("sed -E -i '/[[:punct:]\\d]/d' /file.txt", "d\n5\n", "5\n")]
    public async Task Sed_PosixClassEscapesPreserveInPlaceMatches(string script, string input, string expected)
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", input)]);

        await using var result = await EndToEndHarness.RunScriptAsync(script, tree, new MemoryStore());

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Empty(result.StdErr);
        Assert.Equal(expected, await EndToEndHarness.ReadFileAsync(result.Host, "/file.txt"));
    }

    [Theory]
    [InlineData("sed -i 'sd[\\d]dXd' /file.txt", "X\n5\n")]
    [InlineData("sed -E -i 'sd[\\d]dXd' /file.txt", "X\n5\n")]
    [InlineData("sed -i '\\d[\\d]dd' /file.txt", "5\n")]
    [InlineData("sed -E -i '\\d[\\d]dd' /file.txt", "5\n")]
    public async Task Sed_EscapedBracketDelimiterPreservesInPlaceMatches(string script, string expected)
    {
        var tree = EndToEndHarness.BuildTree([("/file.txt", "d\n5\n")]);

        await using var result = await EndToEndHarness.RunScriptAsync(script, tree, new MemoryStore());

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.Empty(result.StdErr);
        Assert.Equal(expected, await EndToEndHarness.ReadFileAsync(result.Host, "/file.txt"));
    }

    [Fact]
    public async Task Sed_InPlaceEditFailsWhenFileIsReadOnly()
    {
        var tree = TreeSource.Source(
            TreeSource.File(
                "file.txt",
                "a\n",
                DateTimeOffset.UnixEpoch,
                blob: null,
                permission: FileTreePermission.ReadOnly));

        await using var result = await EndToEndHarness.RunScriptAsync("sed -i 's/a/b/' /file.txt", tree, new MemoryStore());

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal("sed: /file.txt: Permission denied\n", result.StdErr);
        Assert.Equal("a\n", await EndToEndHarness.ReadFileAsync(result.Host, "/file.txt"));
    }
}
