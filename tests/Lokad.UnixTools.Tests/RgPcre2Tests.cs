using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tools.Rg;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class RgPcre2Tests
{
    [Fact]
    public async Task Rg_Pcre2_InvalidPattern_ReturnsPcreCompileError()
    {
        var result = await RunAsync("(", "sample\n");

        Assert.Equal(2, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal("rg: PCRE2: Invalid pattern '(': missing closing parenthesis at offset 1.\n", result.StdErr);
    }

    [Theory]
    [InlineData("(*UTF)(*UCP)\\w+", "cafe\ncafé\n", "cafe\ncafé\n")]
    [InlineData("(?|(Sat)ur|(Sun))day", "Saturday\nSunday\nMonday\n", "Saturday\nSunday\n")]
    [InlineData("^(?<p>\\((?:[^()]++|(?&p))*\\))$", "(a)\n((a)(b))\n(a\n", "(a)\n((a)(b))\n")]
    [InlineData("(?(DEFINE)(?<hex>[0-9A-Fa-f]{2}))^(?&hex){3}$", "FFA07C\nXYZ123\n", "FFA07C\n")]
    [InlineData("\\bfoo\\b(*SKIP)(*FAIL)|\\bbar\\b", "foo\nbar\nfoo bar\n", "bar\nfoo bar\n")]
    [InlineData("ab(?C1)cd", "abcd\nabxd\n", "abcd\n")]
    [InlineData("foo(*napla:bar)", "foobar\nfoobaz\n", "foobar\n")]
    [InlineData("foo\\Kbar", "foobar\nfooqux\n", "foobar\n")]
    [InlineData("a\\Rb", "a\u2028b\nplain\n", "a\u2028b\n")]
    [InlineData("^\\X$", "a\n🙂\nab\n", "a\n🙂\n")]
    [InlineData("a\\h+b", "a b\na\t b\na\nb\n", "a b\na\t b\n")]
    [InlineData("a\\V+b", "a b\na-b\na\nb\n", "a b\na-b\n")]
    [InlineData("a\\N+b", "a b\na-b\na\nb\n", "a b\na-b\n")]
    [InlineData("A\\CB", "A1B\nA12B\n", "A1B\n")]
    [InlineData("\\Q1+1=2\\E", "1+1=2\n11=2\n", "1+1=2\n")]
    [InlineData("\\o{141}", "a\nb\n", "a\n")]
    [InlineData("\\x{1F642}", "🙂\nX\n", "🙂\n")]
    [InlineData("\\w++:", "abc:\nabc\n", "abc:\n")]
    [InlineData("(?P<word>\\w+)", "hello\n", "hello\n")]
    [InlineData("(\\w+)-\\g{1}", "abc-abc\nabc-def\n", "abc-abc\n")]
    [InlineData("(?<word>\\w+)-(?P=word)", "abc-abc\nabc-def\n", "abc-abc\n")]
    [InlineData("foo(*pla:bar)", "foobar\nfoobaz\n", "foobar\n")]
    [InlineData("(*atomic:\\d+)x", "123x\n123y\n", "123x\n")]
    [InlineData("\\x{263A}", "☺\nX\n", "☺\n")]
    [InlineData("\\v", "a\u2028b\nplain\n", "a\u2028b\n")]
    public async Task Rg_Pcre2_MatchesLikeRipgrep(string pattern, string content, string expectedOutput)
    {
        var result = await RunAsync(pattern, content);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expectedOutput, result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Rg_ShortP_EnablesPcre2()
    {
        await using var fileSystem = new RgTestHost(TestMemoryBudget.DefaultBytes);
        await fileSystem.AddFileAsync("/file.txt", "Saturday\nSunday\nMonday\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-P", "(?|(Sat)ur|(Sun))day", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("Saturday\nSunday\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_Pcre2_FilePattern_MatchesPcreSyntax()
    {
        await using var fileSystem = new RgTestHost(TestMemoryBudget.DefaultBytes);
        await fileSystem.AddFileAsync("/patterns.txt", "(?|(Sat)ur|(Sun))day\n");
        await fileSystem.AddFileAsync("/file.txt", "Saturday\nSunday\nMonday\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(
            BuildInvocation("rg", "-P", "-f", "/patterns.txt", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("Saturday\nSunday\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_Pcre2OnlyMatchingOutputsEachMatch()
    {
        await using var fileSystem = new RgTestHost(TestMemoryBudget.DefaultBytes);
        await fileSystem.AddFileAsync("/file.txt", "Saturday Sunday Monday\n");

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-P", "-o", "(?|(Sat)ur|(Sun))day", "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        Assert.Equal(0, exitCode);
        Assert.Equal("Saturday\nSunday\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Equal(string.Empty, fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunAsync(string pattern, string content)
    {
        await using var fileSystem = new RgTestHost(TestMemoryBudget.DefaultBytes);
        await fileSystem.AddFileAsync("/file.txt", content);

        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "--pcre2", pattern, "/file.txt")));
        var exitCode = await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None);

        return (
            exitCode,
            fileSystem.GetOutput(FileDescriptor.StdOut),
            fileSystem.GetOutput(FileDescriptor.StdErr));
    }
}
