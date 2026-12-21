using Lokad.UnixTools.Tree;

namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class RepeatedOptionsTests
{
    [Theory]
    [InlineData("wc -l", "wc -ll --lines", 0)]
    [InlineData("wc -wmc", "wc --words -ww --bytes -c --chars -m", 0)]
    [InlineData("uniq -icd", "uniq --count -cc --ignore-case -i --repeated -d", 0)]
    [InlineData("uniq -u", "uniq -uu --unique", 0)]
    [InlineData("nl -p", "nl -pp --no-renumber", 0)]
    [InlineData("column -t", "column -tt --table", 0)]
    [InlineData("paste -s", "paste -s --serial", 0)]
    [InlineData("seq -w 1 11", "seq -ww --equal-width 1 11", 0)]
    [InlineData("cut -s -d: -f2", "cut -ss --only-delimited -d: -f2", 0)]
    [InlineData("cut -b1 --complement", "cut --complement -b1 --complement", 0)]
    [InlineData("stat -t a", "stat -tt --terse a", 0)]
    [InlineData("tree -d dir", "tree -dd dir", 0)]
    [InlineData("comm -12 a b", "comm -112 a b", 0)]
    [InlineData("cmp -s a b", "cmp -ss --silent --quiet a b", 1)]
    [InlineData("cmp -l a b", "cmp -ll --verbose a b", 1)]
    [InlineData("diff -q a b", "diff -qq --brief a b", 1)]
    [InlineData("diff -w a b", "diff -ww --ignore-all-space a b", 1)]
    public async Task RepeatingSwitchPreservesOutputAndStatus(string once, string repeated, int status)
    {
        var input = "a:first\na:first\nb:second\n"u8.ToArray();
        var tree = TreeSource.Source(TreeSource.File("a", "a\nb\n"), TreeSource.File("b", "b\nc\n"),
            TreeSource.Directory("dir", TreeSource.Directory("child"), TreeSource.File("data", "hidden")));
        await using var reference = await EndToEndHarness.RunScriptAsync(once, tree, input);
        await using var actual = await EndToEndHarness.RunScriptAsync(repeated, tree, input);
        Assert.Equal(status, reference.ExitCode);
        Assert.Equal(status, actual.ExitCode);
        Assert.Equal(reference.StdOut, actual.StdOut);
        Assert.Empty(reference.StdErr);
        Assert.Empty(actual.StdErr);
    }

    [Fact]
    public async Task RepeatedAppendWithOptionTerminatorWritesExactlyOnce()
    {
        var tree = TreeSource.Source(TreeSource.File("--append", "before\n"));
        await using var result = await EndToEndHarness.RunScriptAsync("tee -aa --append -- --append", tree, "after\n"u8.ToArray());
        Assert.Equal(0, result.ExitCode);
        Assert.Equal("after\n", result.StdOut);
        Assert.Equal("before\nafter\n", await EndToEndHarness.ReadFileAsync(result.Host, "/--append"));
    }
}
