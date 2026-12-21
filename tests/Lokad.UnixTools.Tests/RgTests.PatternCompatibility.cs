using System.Text;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Tools.Rg;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed partial class RgTests
{
    [Theory]
    [InlineData("-o", @"\b+x", "x\n")]
    [InlineData("-c", @"\b+x", "1\n")]
    [InlineData("-Uo", @"\b+x", "x\n")]
    [InlineData("-o", @"\b?x", "x\n")]
    [InlineData("-o", @"\B*x", "x\n")]
    [InlineData("-o", @"\b{2}x", "x\n")]
    [InlineData("-o", @"\b{0}x", "x\n")]
    [InlineData("-o", @"\A?x", "x\n")]
    [InlineData("-o", @"x\z?", "x\n")]
    [InlineData("-o", "^*x", "x\n")]
    [InlineData("-o", "x$*", "x\n")]
    [InlineData("-o", @"[\w]\b+", "x\n")]
    [InlineData("-o", "(?x)\\b # [ ignored\n + x", "x\n")]
    [InlineData("-Uo", @"\A{0}x", "x\n")]
    public async Task Rg_DefaultRegexSupportsQuantifiedAssertions(string option, string pattern, string expected)
    {
        await using var fileSystem = new RgTestHost();
        fileSystem.Host.SetStandardInput("x\n"u8.ToArray());
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", option, pattern, "-")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Equal(expected, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(@"\b+x")]
    [InlineData("^*x")]
    public async Task Rg_PcreStillRejectsQuantifiedAssertions(string pattern)
    {
        await using var fileSystem = new RgTestHost();
        fileSystem.Host.SetStandardInput("x\n"u8.ToArray());
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-Po", pattern, "-")));

        Assert.Equal(2, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Contains("quantifier does not follow a repeatable item", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-o", "(x){2}", "xx\n")]
    [InlineData("-Po", "(x){2}", "xx\n")]
    [InlineData("-c", "(?:x){1,2}", "1\n")]
    [InlineData("-q", "(x){2}", "")]
    [InlineData("-Uo", "(x){2}", "xx\n")]
    [InlineData("-UPo", "(x){2}", "xx\n")]
    [InlineData("-Uco", "(x){2}", "1\n")]
    [InlineData("-Po", @"(\C){2}", "xx\n")]
    public async Task Rg_CountedGroupsPreserveMatching(string option, string pattern, string expected)
    {
        await using var fileSystem = new RgTestHost();
        fileSystem.Host.SetStandardInput("xx\n"u8.ToArray());
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", option, pattern, "-")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Equal(expected, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(@"\w", "x\n")]
    [InlineData(@"[\w]", "x\n")]
    [InlineData(@"[^\W]", "x\n")]
    [InlineData(@"\W", "²\n")]
    [InlineData(@"[\W]", "²\n")]
    [InlineData(@"[^\w]", "²\n")]
    [InlineData(@"\b", "\n\n")]
    [InlineData(@"\B", "\n")]
    public async Task Rg_DefaultWordEscapesExcludeOtherNumbers(string pattern, string expected)
    {
        await using var fileSystem = new RgTestHost();
        fileSystem.Host.SetStandardInput("x²\n"u8.ToArray());
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-o", pattern, "-")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Equal(expected, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-wo", "x\n")]
    [InlineData("-Fwo", "x\n")]
    [InlineData("-Pwo", "")]
    public async Task Rg_DefaultAndFixedWordBoundariesAgree(string option, string expected)
    {
        await using var fileSystem = new RgTestHost();
        fileSystem.Host.SetStandardInput("x²\n"u8.ToArray());
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", option, "x", "-")));

        Assert.Equal(expected.Length == 0 ? 1 : 0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Equal(expected, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-Uc", @"\B", "2\n")]
    [InlineData("-Uo", @"\B", "\n\n\n")]
    [InlineData("-Um1", @"\B", "ax bx\n")]
    [InlineData("-Uc", @"[^\W]", "2\n")]
    [InlineData("-Uco", @"[^\W]", "7\n")]
    [InlineData("-Um1", @"[^\W]", "ax bx\n")]
    public async Task Rg_DefaultWordNormalizationPreservesMultilineLineSelection(string option, string pattern, string expected)
    {
        await using var fileSystem = new RgTestHost();
        fileSystem.Host.SetStandardInput("ax bx\nxy z\n"u8.ToArray());
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", option, pattern, "-")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Equal(expected, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(@"\w+", "x\u0903\u20dd\u200c\u200d²\n", "x\u0903\u20dd\u200c\u200d\n")]
    [InlineData(@"[\w^]", "^²x\n", "^\nx\n")]
    [InlineData(@"[^a\W]", "ax²\n", "x\n")]
    [InlineData(@"[\W[:digit:]]", "x²7\n", "²\n7\n")]
    [InlineData(@"[]\w]", "x]²\n", "x\n]\n")]
    [InlineData(@"[\w ]", "x ²\n", "x\n \n")]
    [InlineData(@"[\w\b]", "x\b²\n", "x\n\b\n")]
    [InlineData(@"[\\w]", "\\wx\n", "\\\nw\n")]
    [InlineData(@"\\b", "\\b\n", "\\b\n")]
    [InlineData(@"[\Q\w\E]", "\\w\n", "\\\nw\n")]
    [InlineData(@"\Q[\w]\E", "[\\w]\n", "[\\w]\n")]
    [InlineData("(?x)# \\w ignored\n\\w", "x²\n", "x\n")]
    [InlineData("(?x)[\\w] # ] ignored\nx", "ax\n", "ax\n")]
    [InlineData("(?x)[a] # \\w ] ignored\nx", "ax\n", "ax\n")]
    [InlineData("(?x)[\\w\\]] # ] ignored\nx", "ax ]x\n", "ax\n]x\n")]
    [InlineData("(?x)[\\w[:punct:]] # ] ignored\nx", "ax ]x\n", "ax\n]x\n")]
    [InlineData("(?x)[\\w\\Q]\\E] # ] ignored\nx", "ax ]x\n", "ax\n]x\n")]
    [InlineData("(?x)[\\w\\c]] # ] ignored\nx", "ax \u001dx\n", "ax\n\u001dx\n")]
    [InlineData(@"(x#)\b+x", "x#x\n", "x#x\n")]
    [InlineData(@"(?x)(?-x:#)\b+x", "#x\n", "#x\n")]
    [InlineData("(?x:\\b # [ ignored\n +)x", "x\n", "x\n")]
    [InlineData(@"(?# [ ^ \b+)\b+x", "x\n", "x\n")]
    [InlineData(@"[\b^$]\b+x", "\bx ^x $x\n", "\bx\n^x\n$x\n")]
    [InlineData(@"\^+\b+x", "^^x\n", "^^x\n")]
    [InlineData(@"\\\b+x", "\\x\n", "\\x\n")]
    [InlineData(@"\Q\b+^$[\E\b+x", "\\b+^$[x\n", "\\b+^$[x\n")]
    [InlineData(@"\c^\b+x", "\u001ex\n", "\u001ex\n")]
    [InlineData(@"\p{^L}\b+x", "@x\n", "@x\n")]
    [InlineData(@"(\b)+(x)\2", "xx\n", "xx\n")]
    public async Task Rg_DefaultWordNormalizationPreservesTokenContext(string pattern, string input, string expected)
    {
        await using var fileSystem = new RgTestHost();
        fileSystem.Host.SetStandardInput(Encoding.UTF8.GetBytes(input));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-o", pattern, "-")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Equal(expected, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("-o", @"\v", "\v\n")]
    [InlineData("-o", @"[\v]", "\v\n")]
    [InlineData("-Po", @"\v", "\v\n\f\n\r\n")]
    [InlineData("-o", @"\s", "\v\n\f\n\r\n\u00a0\n")]
    [InlineData("-o", @"[\s]", "\v\n\f\n\r\n\u00a0\n")]
    [InlineData("-Po", @"\s", "\v\n\f\n\r\n\u180e\n\u00a0\n")]
    [InlineData("-o", @"\S", "\u180e\nx\n")]
    [InlineData("-o", @"[\S]", "\u180e\nx\n")]
    [InlineData("-o", @"[^\s]", "\u180e\nx\n")]
    [InlineData("-o", @"[^\S]", "\v\n\f\n\r\n\u00a0\n")]
    [InlineData("-Po", @"\S", "x\n")]
    public async Task Rg_DefaultWhitespaceEscapesKeepTheirMeaning(string option, string pattern, string expected)
    {
        await using var fileSystem = new RgTestHost();
        fileSystem.Host.SetStandardInput(Encoding.UTF8.GetBytes("\v\f\r\u180e\u00a0x\n"));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", option, pattern, "-")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Equal(expected, fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData(@"\\v", @"\v")]
    [InlineData(@"\\s", @"\s")]
    [InlineData(@"\\S", @"\S")]
    public async Task Rg_DefaultEscapeNormalizationPreservesLiteralBackslashes(string pattern, string expected)
    {
        await using var fileSystem = new RgTestHost();
        fileSystem.Host.SetStandardInput("\\v \\s \\S\n"u8.ToArray());
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-o", pattern, "-")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Equal(expected + "\n", fileSystem.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Theory]
    [InlineData("éx🙂\n", "C30A780AF00A")]
    [InlineData("éx🙂", "C30A780AF00A")]
    [InlineData("ASCII\n", "410A530A430A490A490A")]
    public async Task Rg_PcreByteEscapeContinuesAfterPartialScalars(string input, string expectedHex)
    {
        await using var fileSystem = new RgTestHost();
        fileSystem.Host.SetStandardInput(Encoding.UTF8.GetBytes(input));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-Po", @"\C", "-")));

        Assert.Equal(0, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Equal(Convert.FromHexString(expectedHex), fileSystem.Host.StandardOutput.Content.ToArray());
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_PcreByteEscapeBoundsRepeatedValidation()
    {
        await using var fileSystem = new RgTestHost();
        fileSystem.Host.SetStandardInput(Encoding.UTF8.GetBytes(new string('é', 16_384) + "\n"));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-Po", @"\C", "-")));

        Assert.Equal(2, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Contains("regex UTF-8 validation exceeds 512MiB", fileSystem.GetOutput(FileDescriptor.StdErr));
    }

    [Fact]
    public async Task Rg_DefaultRegexRejectsPcreByteEscapeBeforeOutput()
    {
        await using var fileSystem = new RgTestHost();
        fileSystem.Host.SetStandardInput("éx\n"u8.ToArray());
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-o", @"\C", "-")));

        Assert.Equal(2, await tool.ExecuteAsync(fileSystem.Host, CancellationToken.None));
        Assert.Contains("regex parse error", fileSystem.GetOutput(FileDescriptor.StdErr));
        Assert.Empty(fileSystem.GetOutput(FileDescriptor.StdOut));
    }

    [Fact]
    public async Task Rg_OnlyMatchingStopsBeforeLaterRegexWork()
    {
        await using var fileSystem = await OutputInputAsync(OutputInputKind.Inline, "x" + new string('a', 4000) + "!\n");
        var host = OutputHost(fileSystem.Host, appendFailed: true);
        host.EnqueuePathInfo(new FilePathInfo(FilePathKind.File, default));
        var tool = Assert.IsType<Rg>(SearchTestTools.ParseRg(BuildInvocation("rg", "-Po", "x|(a+)+$", "/input")));

        Assert.Equal(2, await tool.ExecuteAsync(host, CancellationToken.None));
        AssertOutput(host, "/input:x\n");
    }
}
