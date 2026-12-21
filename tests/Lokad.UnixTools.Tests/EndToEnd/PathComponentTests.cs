namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class PathComponentTests
{
    [Theory]
    [InlineData("basename -- /a/x", "x\n")]
    [InlineData("basename -az --multiple --zero -- -x / /dir/x///", "-x\0/\0x\0")]
    [InlineData("basename -s.txt a.txt b.txt .txt", "a\nb\n.txt\n")]
    [InlineData("basename --suffix=.txt -s .x a.x d/b.txt", "a\nb.txt\n")]
    [InlineData("basename -s -- name--", "name\n")]
    [InlineData("basename -a x -z --", "x\n-z\n--\n")]
    [InlineData("basename a-z -z", "a\n")]
    [InlineData("dirname -zz --zero -- x/y -z / /a//b///", "x\0.\0/\0/a\0")]
    [InlineData("dirname a/b -z", "a\0")]
    public async Task OptionsAndOperandsPreserveLexicalSpelling(string script, string expected)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([]));
        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal(expected, result.StdOut);
    }

    [Theory]
    [InlineData("basename a b c")]
    [InlineData("basename -s")]
    [InlineData("basename --multiple=x a")]
    [InlineData("dirname --zero=yes a")]
    [InlineData("dirname -s suffix a")]
    [InlineData("dirname --")]
    public async Task RejectsInvalidOptionsOrArityBeforeOutput(string script)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([]));
        Assert.Equal(1, result.ExitCode);
        Assert.NotEmpty(result.StdErr);
        Assert.Empty(result.StdOut);
    }
}
