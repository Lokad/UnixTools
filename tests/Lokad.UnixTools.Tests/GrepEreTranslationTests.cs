
namespace Lokad.UnixTools.Tests;

/// <summary>
/// Unit tests for <see cref="Examples.PosixRegexDialect.TranslateEreToNet"/>.
/// </summary>
public sealed class GrepEreTranslationTests
{
    [Theory]
    [InlineData("abc", "abc")]
    [InlineData("a.c", "a.c")]
    [InlineData("a|b", "a|b")]
    [InlineData("^abc$", "^abc$")]
    public void Literal_and_metachar_passthrough(string ere, string expected)
    {
        Assert.Equal(expected, Examples.PosixRegexDialect.TranslateEreToNet(ere, gnuEscapes: true));
    }

    [Theory]
    [InlineData("a\\dc", "adc")]
    public void Backslash_non_metachar_strips_backslash(string ere, string expected)
    {
        Assert.Equal(expected, Examples.PosixRegexDialect.TranslateEreToNet(ere, gnuEscapes: true));
    }

    [Theory]
    [InlineData("a\\*c", "a\\*c")]
    [InlineData("a\\.c", "a\\.c")]
    [InlineData("a\\(c", "a\\(c")]
    [InlineData("a\\)c", "a\\)c")]
    [InlineData("a\\[c", "a\\[c")]
    [InlineData("a\\{c", "a\\{c")]
    [InlineData("a\\|c", "a\\|c")]
    [InlineData("a\\+c", "a\\+c")]
    [InlineData("a\\?c", "a\\?c")]
    [InlineData("a\\^c", "a\\^c")]
    [InlineData("a\\$c", "a\\$c")]
    [InlineData("a\\\\c", "a\\\\c")]
    public void Backslash_metachar_preserves_escape(string ere, string expected)
    {
        Assert.Equal(expected, Examples.PosixRegexDialect.TranslateEreToNet(ere, gnuEscapes: true));
    }

    [Theory]
    [InlineData("[[:alpha:]]", "[a-zA-Z]")]
    [InlineData("[[:digit:]]", "[0-9]")]
    [InlineData("[[:lower:]]", "[a-z]")]
    [InlineData("[[:upper:]]", "[A-Z]")]
    [InlineData("[[:xdigit:]]", "[0-9a-fA-F]")]
    public void Posix_classes_expanded(string ere, string expected)
    {
        Assert.Equal(expected, Examples.PosixRegexDialect.TranslateEreToNet(ere, gnuEscapes: true));
    }

    [Theory]
    [InlineData("{abc", "\\{abc")]
    [InlineData("{1", "\\{1")]
    [InlineData("a{b", "a\\{b")]
    [InlineData("a{1", "a\\{1")]
    [InlineData("a{1a}", "a\\{1a}")]
    [InlineData("a{,2}", "a\\{,2}")]
    [InlineData("a{,}", "a\\{,}")]
    [InlineData("a{1,*}", "a\\{1,*}")]
    public void Invalid_brace_escaped(string ere, string expected)
    {
        Assert.Equal(expected, Examples.PosixRegexDialect.TranslateEreToNet(ere, gnuEscapes: true));
    }

    [Theory]
    [InlineData("a{1}b", "a{1}b")]
    [InlineData("a{1,}b", "a{1,}b")]
    [InlineData("a{1,2}b", "a{1,2}b")]
    [InlineData("a{0,0}b", "a{0,0}b")]
    public void Valid_brace_quantifier_passthrough(string ere, string expected)
    {
        Assert.Equal(expected, Examples.PosixRegexDialect.TranslateEreToNet(ere, gnuEscapes: true));
    }

    [Theory]
    [InlineData(")", "\\)")]
    [InlineData("a)b", "a\\)b")]
    [InlineData("(a))", "(a)\\)")]
    public void Unmatched_close_paren_escaped(string ere, string expected)
    {
        Assert.Equal(expected, Examples.PosixRegexDialect.TranslateEreToNet(ere, gnuEscapes: true));
    }

    [Theory]
    [InlineData("(a)", "(a)")]
    [InlineData("(a)(b)", "(a)(b)")]
    [InlineData("((a))", "((a))")]
    public void Matched_parens_passthrough(string ere, string expected)
    {
        Assert.Equal(expected, Examples.PosixRegexDialect.TranslateEreToNet(ere, gnuEscapes: true));
    }

    [Fact]
    public void Complex_mixed_parens()
    {
        // \()\((a\())(b)) from the GNU fixture
        var result = Examples.PosixRegexDialect.TranslateEreToNet("\\()\\((a\\())(b))", gnuEscapes: true);
        Assert.Equal("\\(\\)\\((a\\()\\)(b)\\)", result);
    }
}
