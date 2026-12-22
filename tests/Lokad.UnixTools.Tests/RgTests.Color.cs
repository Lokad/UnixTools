using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools.Rg;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    private const string AnsiReset = "\e[0m";
    private const string AnsiRed = AnsiReset + "\e[1m\e[31m";
    private const string FirstLine = AnsiReset + "\e[32m1" + AnsiReset;
    private const string FirstColumn = AnsiReset + "1" + AnsiReset;
    private const string PathF = AnsiReset + "\e[35mf" + AnsiReset;
    private const string A = AnsiRed + "a" + AnsiReset;
    private const string AA = AnsiRed + "aa" + AnsiReset;

    [Theory]
    [InlineData("--color=always", AA + " " + A + "\n")]
    [InlineData("--color=never --color=ansi", AA + " " + A + "\n")]
    [InlineData("--color=always --color=never --color always", AA + " " + A + "\n")]
    [InlineData("--color=always --color=auto", "aa a\n")]
    [InlineData("--color=always -c", "1\n")]
    [InlineData("--color=always -Hc", PathF + ":1\n")]
    [InlineData("--color=always -l", PathF + "\n")]
    [InlineData("--color=always -q", "")]
    [InlineData("--color=always -o", A + "\n" + A + "\n" + A + "\n")]
    [InlineData("--color=always -nH --column", PathF + ":" + FirstLine + ":" + FirstColumn + ":" + AA + " " + A + "\n")]
    [InlineData("--color=always -nH --heading", PathF + "\n" + FirstLine + ":" + AA + " " + A + "\n")]
    [InlineData("--color=always -H0", PathF + "\0" + AA + " " + A + "\n")]
    [InlineData("--color=always -r ZZ", AnsiRed + "ZZZZ" + AnsiReset + " " + AnsiRed + "ZZ" + AnsiReset + "\n")]
    [InlineData("--color=always -M2", "[Omitted long line with 3 matches]\n")]
    [InlineData("--color=always -M2 --max-columns-preview", AA + " [... 1 more match]\n")]
    public Task HighlightingRespectsOutputMode(string flags, string expected) =>
        CheckColorsAsync(flags, "a", "aa a\nb\n", expected);

    [Theory]
    [InlineData("-nU", "a\\nb", "aa\nb\n", FirstLine + ":a" + A + "\n" + AnsiReset + "\e[32m2" + AnsiReset + ":" + AnsiRed + "b" + AnsiReset + "\n")]
    [InlineData("-Fv -C1", "a", "a\nb\na\n", A + "\nb\n" + A + "\n")]
    [InlineData("--trim", "a+", "   aa a\n", AA + " " + A + "\n")]
    [InlineData("--vimgrep", "a", "aa\n", PathF + ":" + FirstLine + ":" + FirstColumn + ":" + A + "a\n" +
        PathF + ":" + FirstLine + ":" + AnsiReset + "2" + AnsiReset + ":a" + A + "\n")]
    [InlineData("-F -o -r xx", "a", "a\n", AnsiRed + "xx" + AnsiReset + "\n")]
    [InlineData("-n", "^", "aa\n", FirstLine + ":aa\n")]
    [InlineData("-F", "a", "a", A + "\n")]
    public Task HighlightOnlyTheSelectedByteRanges(string flags, string pattern, string data, string expected) =>
        CheckColorsAsync("--color=always " + flags, pattern, data, expected);

    private static async Task CheckColorsAsync(string flags, string pattern, string data, string expected)
    {
        var budget = new MemoryGovernor(TestMemoryBudget.DefaultBytes);
        var host = new MockFileSystem { MemoryBudget = budget };
        host.AddFile("/f", data);
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", [..flags.Split(' '), pattern, "f"])));
        Assert.Equal(0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(expected, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
        Assert.Equal(0, host.OpenFileCount);
        Assert.Equal(0, budget.ReservedBytes);
    }
}
