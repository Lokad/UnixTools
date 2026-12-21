using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Tools;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

/// <summary> Test compatibility between our 'grep' and GNU grep. </summary>
/// <remarks>
///     We only care about success/failure of the match, as we do not provide guarantees about what
///     happens when the pattern is malformed.
/// </remarks>
public sealed class GrepGnuFixtureTests
{
    [Theory]
    [InlineData("a\\(b\\)c", "abc")]
    [InlineData("a(", "a(")]
    [InlineData("a(b", "a(b")]
    [InlineData("a)", "a)")]
    [InlineData("a\\(\\)b", "ab")]
    [InlineData("a^b", "a^b")]
    [InlineData("a$b", "a$b")]
    [InlineData("a*\\(^b$\\)c*", "b")]
    [InlineData("|", "|")]
    [InlineData("*", "*")]
    [InlineData("\\(\\)", "abc")]
    [InlineData("^*", "*")]
    [InlineData("{", "{")]
    [InlineData("a\\(\\([bc]\\)\\2\\)*d", "abbccd")]
    [InlineData("a\\(\\(b\\)*\\2\\)*d", "abbbd")]
    [InlineData("\\(a\\)\\1bcd", "aabcd")]
    [InlineData("\\(a\\)\\1bc*d", "aabcd")]
    [InlineData("\\(a\\)\\1bc*d", "aabd")]
    [InlineData("\\(a\\)\\1bc*d", "aabcccd")]
    [InlineData("^\\(a\\)\\1b\\(c\\)*cd$", "aabcccd")]
    [InlineData("a\\(*\\)b", "a*b")]
    [InlineData("a\\(**\\)b", "ab")]
    [InlineData("*a", "*a")]
    [InlineData("**a", "a")]
    [InlineData("a\\{1\\}b", "ab")]
    [InlineData("a\\{1,\\}b", "ab")]
    [InlineData("a\\{1,2\\}b", "aab")]
    [InlineData("a\\{,2\\}", "a\\{,2\\}")]
    [InlineData("a\\{,\\}", "a\\{,\\}")]
    [InlineData("ab\\{0,0\\}c", "abcac")]
    [InlineData("ab\\{0,1\\}c", "abcac")]
    [InlineData("ab\\{0,3\\}c", "abbcac")]
    [InlineData("ab\\{1,1\\}c", "acabc")]
    [InlineData("ab\\{1,3\\}c", "acabc")]
    [InlineData("ab\\{2,2\\}c", "abcabbc")]
    [InlineData("ab\\{2,4\\}c", "abcabbc")]
    [InlineData("-\\{0,1\\}[0-9]*$", "-5")]
    [InlineData(@"foo\b*", "foo*")]
    public async Task Grep_GnuBre_SuccessCases(string pattern, string input)
    {
        var exitCode = await ExecuteAsync(pattern, input, useExtendedRegex: false);
        Assert.Equal(0, exitCode);
    }

    [Theory]
    [InlineData("a\\(b*\\)c\\1d", "abbcbd")]
    [InlineData("a\\(b*\\)c\\1d", "abbcbbbd")]
    [InlineData("^\\(.\\)\\1", "abc")]
    [InlineData("a\\(\\([bc]\\)\\2\\)*d", "abbcbd")]
    [InlineData("a\\(b\\)?c\\1d", "acd")]
    [InlineData(@"foo\b*", "foo")]
    public async Task Grep_GnuBre_FailureCases(string pattern, string input)
    {
        var exitCode = await ExecuteAsync(pattern, input, useExtendedRegex: false);
        Assert.Equal(1, exitCode);
    }

    [Theory]
    [InlineData("a", "a")]
    [InlineData("abc", "abc")]
    [InlineData("abc|de", "abc")]
    [InlineData("a|b|c", "abc")]
    [InlineData("a(b)c", "abc")]
    [InlineData("a\\(", "a(")]
    [InlineData("a()b", "ab")]
    [InlineData("^abc$", "abc")]
    [InlineData("^", "abc")]
    [InlineData("$", "abc")]
    [InlineData("a*(^b$)c*", "b")]
    [InlineData("()", "abc")]
    [InlineData("a.c", "abc")]
    [InlineData("a[bc]d", "abd")]
    [InlineData("a\\*c", "a*c")]
    [InlineData("a\\\\b", "a\\b")]
    [InlineData("a\\\\\\*b", "a\\*b")]
    [InlineData("a\\[b", "a[b")]
    [InlineData("a$", "a")]
    [InlineData("a\\$", "a$")]
    [InlineData("a\\\\$", "a\\")]
    [InlineData("ab*c", "abc")]
    [InlineData("ab+c", "abc")]
    [InlineData("ab?c", "abc")]
    [InlineData("{abc", "{abc")]
    [InlineData("{1", "{1")]
    [InlineData("a{b", "a{b")]
    [InlineData("a{1}b", "ab")]
    [InlineData("a{1,}b", "ab")]
    [InlineData("a{1,2}b", "aab")]
    [InlineData("a{1", "a{1")]
    [InlineData("a{1a}", "a{1a}")]
    [InlineData("a{,2}", "a{,2}")]
    [InlineData("a{,}", "a{,}")]
    [InlineData("a{1,*}", "a{1,,,}")]
    [InlineData("ab{0,0}c", "abcac")]
    [InlineData("ab{0,1}c", "abcac")]
    [InlineData("ab{0,3}c", "abbcac")]
    [InlineData("ab{1,1}c", "acabc")]
    [InlineData("ab{1,3}c", "acabc")]
    [InlineData("ab{2,2}c", "abcabbc")]
    [InlineData("ab{2,4}c", "abcabbc")]
    [InlineData("a[b]c", "abc")]
    [InlineData("a[ab]c", "abc")]
    [InlineData("a[^ab]c", "adc")]
    [InlineData("a[]b]c", "a]c")]
    [InlineData("a[[b]c", "a[c")]
    [InlineData("a[-b]c", "a-c")]
    [InlineData("a[^]b]c", "adc")]
    [InlineData("a[^-b]c", "adc")]
    [InlineData("a[b-]c", "a-c")]
    [InlineData("a[1-3]c", "a2c")]
    [InlineData("a[[:alpha:]]c", "abc")]
    [InlineData("[[:digit:]]+", "a019b")]
    [InlineData("[[:lower:]]+", "AabC")]
    [InlineData("[[:upper:]]+", "aBCd")]
    [InlineData("[[:xdigit:]]+", "p0f3Cq")]
    [InlineData("a(((b)))c", "abc")]
    [InlineData("a(b|(c))d", "abd")]
    [InlineData("a(b*|c)d", "abbd")]
    [InlineData("a[ab]{20}", "aaaaabaaaabaaaabaaaab")]
    [InlineData("a[ab][ab][ab][ab][ab][ab][ab][ab][ab][ab][ab][ab][ab][ab][ab][ab][ab][ab][ab][ab]", "aaaaabaaaabaaaabaaaab")]
    [InlineData("a[ab][ab][ab][ab][ab][ab][ab][ab][ab][ab][ab][ab][ab][ab][ab][ab][ab][ab][ab][ab](wee|week)(knights|night)", "aaaaabaaaabaaaabaaaabweeknights")]
    [InlineData("12345678901234567890123456789", "a12345678901234567890123456789b")]
    [InlineData("123456789012345678901234567890", "a123456789012345678901234567890b")]
    [InlineData("1234567890123456789012345678901", "a1234567890123456789012345678901b")]
    [InlineData("12345678901234567890123456789012", "a12345678901234567890123456789012b")]
    [InlineData("123456789012345678901234567890123", "a123456789012345678901234567890123b")]
    [InlineData("1234567890123456789012345678901234567890123456789012345678901234567890", "a1234567890123456789012345678901234567890123456789012345678901234567890b")]
    [InlineData("[ab][cd][ef][gh][ij][kl][mn]", "xacegikmoq")]
    [InlineData("[ab][cd][ef][gh][ij][kl][mn][op]", "xacegikmoq")]
    [InlineData("[ab][cd][ef][gh][ij][kl][mn][op][qr]", "xacegikmoqy")]
    [InlineData("[ab][cd][ef][gh][ij][kl][mn][op][q]", "xacegikmoqy")]
    [InlineData("abc", "xabcy")]
    [InlineData("a[^b]c", "adc")]
    [InlineData("[a]b[c]", "abc")]
    [InlineData("[a]b[a]", "aba")]
    [InlineData("[abc]b[abc]", "abc")]
    [InlineData("[abc]b[abd]", "abd")]
    [InlineData("a(b?c)+d", "accd")]
    [InlineData("(wee|week)(knights|night)", "weeknights")]
    [InlineData("(we|wee|week|frob)(knights|night|day)", "weeknights")]
    [InlineData("a[bc]d", "xyzaaabcaababdacd")]
    [InlineData("a[ab]c", "aaabc")]
    [InlineData("a*", "b")]
    [InlineData("/\\*.*\\*/", "/*x*/")]
    [InlineData("/\\*.*\\*/", "/*x*/y/*z*/")]
    [InlineData("/\\*([^*]|\\*[^/])*\\*/", "/*x*/")]
    [InlineData("/\\*([^*]|\\*[^/])*\\*/", "/*x*/y/*z*/")]
    [InlineData("/\\*([^*]|\\*[^/])*\\*/", "/*x**/y/*z*/")]
    [InlineData("/\\*([^*]|\\*+[^*/])*\\*+/", "/*x*/")]
    [InlineData("/\\*([^*]|\\*+[^*/])*\\*+/", "/*x*/y/*z*/")]
    [InlineData("/\\*([^*]|\\*+[^*/])*\\*+/", "/*x**/y/*z*/")]
    [InlineData("/\\*([^*]|\\*+[^*/])*\\*+/", "/*x****/y/*z*/")]
    [InlineData("/\\*([^*]|\\*+[^*/])*\\*+/", "/*x**x*/y/*z*/")]
    [InlineData("/\\*([^*]|\\*+[^*/])*\\*+/", "/*x***x/y/*z*/")]
    [InlineData("(A[1])|(A[2])|(A[3])|(A[4])|(A[5])|(A[6])|(A[7])|(A[8])|(A[9])|(A[A])", "A1")]
    [InlineData("abcdefghijklmnop", "abcdefghijklmnop")]
    [InlineData("abcdefghijklmnopqrstuv", "abcdefghijklmnopqrstuv")]
    [InlineData("CC[13]1|a{21}[23][EO][123][Es][12]a{15}aa[34][EW]aaaaaaa[X]a", "CC11")]
    [InlineData("a?b", "ab")]
    [InlineData(")", ")")]
    [InlineData("\\()\\((a\\())(b))", "()(a()b)")]
    public async Task Grep_GnuEre_SuccessCases(string pattern, string input)
    {
        var exitCode = await ExecuteAsync(pattern, input, useExtendedRegex: true);
        Assert.Equal(0, exitCode);
    }

    [Theory]
    [InlineData("a^b", "a^b")]
    [InlineData("a$b", "a$b")]
    [InlineData("&C", "NO")]
    [InlineData("a$", "a$")]
    [InlineData("a\\$", "a")]
    [InlineData("a\\\\$", "a")]
    [InlineData("a\\\\$", "a$")]
    [InlineData("a\\\\$", "a\\$")]
    [InlineData("a{1a", "aa")]
    [InlineData("a[^b]c", "abc")]
    [InlineData(")", "x")]
    [InlineData(@"foo\b*", "food")]
    public async Task Grep_GnuEre_FailureCases(string pattern, string input)
    {
        var exitCode = await ExecuteAsync(pattern, input, useExtendedRegex: true);
        Assert.Equal(1, exitCode);
    }

    [Theory]
    [InlineData(@"foo\sbar", "foo bar", "foosbar")]
    [InlineData(@"\bfoo\b", "foo!", "bfoob")]
    [InlineData(@"a\Bc", "ac", "aBc")]
    [InlineData(@".\B", "\r", "a")]
    [InlineData(@"\<foo\>", "a foo!", "a_food")]
    [InlineData(@"^\w\w\w$", "é_3", "a-b")]
    [InlineData(@"^\W$", "!", "_")]
    [InlineData(@"^\w$", "١", "²")]
    [InlineData(@"^\w$", "Ⅰ", "\u203F")]
    [InlineData(@"^\W$", "\u0301", "é")]
    [InlineData(@"\bfoo\b", "foo²", "fooé")]
    [InlineData(@"foo\B", "fooé", "foo\u0301")]
    [InlineData(@"\<foo\>", "²foo\u0301", "éfoo")]
    [InlineData(@"^\s$", "\u2003", "\u00A0")]
    [InlineData(@"^\S$", "\u2007", "\t")]
    [InlineData(@"^\S$", "a", " ")]
    [InlineData(@"^[\w]$", "w", "a")]
    [InlineData(@"^\\s$", @"\s", " ")]
    public async Task GnuEscapesInBasicAndExtendedPatterns(string pattern, string match, string miss)
    {
        foreach (var extended in new[] { false, true })
        {
            Assert.Equal(0, await ExecuteAsync(pattern, match, extended));
            Assert.Equal(1, await ExecuteAsync(pattern, miss, extended));
        }
    }

    private static async Task<int> ExecuteAsync(string pattern, string input, bool useExtendedRegex)
    {
        var fileSystem = new MockFileSystem();
        fileSystem.SetStandardInput(input + "\n");

        var arguments = new List<string>(3);
        if (useExtendedRegex)
        {
            arguments.Add("-E");
        }

        arguments.Add("--");
        arguments.Add(pattern);
        var invocation = new CommandInvocation("grep", arguments.Select(ShellValue.FromText).ToArray(), currentDirectory: ShellPath.Root, [], stdIn: null, stdOut: null, stdErr: null);
        var tool = Assert.IsType<Grep>(SearchTestTools.ParseGrep(invocation));
        return await tool.ExecuteAsync(fileSystem, CancellationToken.None);
    }
}
