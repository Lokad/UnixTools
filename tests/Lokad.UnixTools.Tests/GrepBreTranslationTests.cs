
namespace Lokad.UnixTools.Tests;

/// <summary>
/// Unit tests for <see cref="Examples.PosixRegexDialect.TranslateBreToNet"/>.
/// </summary>
public sealed class GrepBreTranslationTests
{
    [Theory]
    [InlineData("abc", "abc")]
    [InlineData("a.c", "a.c")]
    public void Literal_and_dot_passthrough(string bre, string expected)
    {
        Assert.Equal(expected, Examples.PosixRegexDialect.TranslateBreToNet(bre, gnuEscapes: true));
    }

    [Theory]
    [InlineData("a\\(b\\)c", "a(b)c")]
    [InlineData("\\(\\)", "()")]
    [InlineData("a\\(\\(b\\)\\)", "a((b))")]
    public void Groups_translated(string bre, string expected)
    {
        Assert.Equal(expected, Examples.PosixRegexDialect.TranslateBreToNet(bre, gnuEscapes: true));
    }

    [Theory]
    [InlineData("a(b", "a\\(b")]
    [InlineData("a)", "a\\)")]
    [InlineData("a(", "a\\(")]
    public void Literal_parens_escaped(string bre, string expected)
    {
        Assert.Equal(expected, Examples.PosixRegexDialect.TranslateBreToNet(bre, gnuEscapes: true));
    }

    [Theory]
    [InlineData("\\(a\\)\\1", "(a)\\1")]
    [InlineData("\\(a\\)\\2", "(a)\\2")]
    public void Backreferences_preserved(string bre, string expected)
    {
        Assert.Equal(expected, Examples.PosixRegexDialect.TranslateBreToNet(bre, gnuEscapes: true));
    }

    [Theory]
    [InlineData("a\\{1\\}b", "a{1}b")]
    [InlineData("a\\{1,\\}b", "a{1,}b")]
    [InlineData("a\\{1,2\\}b", "a{1,2}b")]
    [InlineData("ab\\{0,3\\}c", "ab{0,3}c")]
    public void Valid_intervals_translated(string bre, string expected)
    {
        Assert.Equal(expected, Examples.PosixRegexDialect.TranslateBreToNet(bre, gnuEscapes: true));
    }

    [Theory]
    [InlineData("a\\{,2\\}", "a\\\\\\{,2\\\\\\}")]
    [InlineData("a\\{,\\}", "a\\\\\\{,\\\\\\}")]
    public void Invalid_intervals_become_literal(string bre, string expected)
    {
        Assert.Equal(expected, Examples.PosixRegexDialect.TranslateBreToNet(bre, gnuEscapes: true));
    }

    [Theory]
    [InlineData("*", "\\*")]
    [InlineData("*a", "\\*a")]
    [InlineData("**a", "\\**a")]
    [InlineData("ab*c", "ab*c")]
    public void Star_context_sensitivity(string bre, string expected)
    {
        Assert.Equal(expected, Examples.PosixRegexDialect.TranslateBreToNet(bre, gnuEscapes: true));
    }

    [Fact]
    public void Star_after_group_open_is_literal()
    {
        // a\(*\)b → a(\*)b
        Assert.Equal("a(\\*)b", Examples.PosixRegexDialect.TranslateBreToNet("a\\(*\\)b", gnuEscapes: true));
    }

    [Fact]
    public void Star_literal_then_quantified_after_group_open()
    {
        // a\(**\)b → a(\**)b
        Assert.Equal("a(\\**)b", Examples.PosixRegexDialect.TranslateBreToNet("a\\(**\\)b", gnuEscapes: true));
    }

    [Theory]
    [InlineData("^abc$", "^abc$")]
    [InlineData("^abc", "^abc")]
    [InlineData("abc$", "abc$")]
    public void Anchors_at_boundaries(string bre, string expected)
    {
        Assert.Equal(expected, Examples.PosixRegexDialect.TranslateBreToNet(bre, gnuEscapes: true));
    }

    [Theory]
    [InlineData("a^b", "a\\^b")]
    [InlineData("a$b", "a\\$b")]
    public void Anchors_in_middle_become_literal(string bre, string expected)
    {
        Assert.Equal(expected, Examples.PosixRegexDialect.TranslateBreToNet(bre, gnuEscapes: true));
    }

    [Theory]
    [InlineData("a+b", "a\\+b")]
    [InlineData("a?b", "a\\?b")]
    [InlineData("a|b", "a\\|b")]
    [InlineData("{", "\\{")]
    public void Net_special_chars_escaped(string bre, string expected)
    {
        Assert.Equal(expected, Examples.PosixRegexDialect.TranslateBreToNet(bre, gnuEscapes: true));
    }

    [Theory]
    [InlineData("a\\.b", "a\\.b")]
    [InlineData("a\\*b", "a\\*b")]
    [InlineData("a\\\\b", "a\\\\b")]
    public void Backslash_metachar_preserves_escape(string bre, string expected)
    {
        Assert.Equal(expected, Examples.PosixRegexDialect.TranslateBreToNet(bre, gnuEscapes: true));
    }

    [Theory]
    [InlineData("a\\dc", "adc")]
    public void Backslash_non_metachar_strips_backslash(string bre, string expected)
    {
        Assert.Equal(expected, Examples.PosixRegexDialect.TranslateBreToNet(bre, gnuEscapes: true));
    }
}
