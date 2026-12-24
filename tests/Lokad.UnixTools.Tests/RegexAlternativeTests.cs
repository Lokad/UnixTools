using Lokad.UnixTools.Examples;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tests;

public sealed class RegexAlternativeTests
{
    [Theory]
    [InlineData(UnixRegexTextMode.Bytes, false)]
    [InlineData(UnixRegexTextMode.Utf8, false)]
    [InlineData(UnixRegexTextMode.Utf8, true)]
    public void LiteralMatchesUseOriginalByteOffsetsAndHonorEarlyStop(UnixRegexTextMode mode, bool stop)
    {
        var budget = new MemoryGovernor(PcreNetUnixRegexEngine.WorkspaceBytes);
        Assert.True(PcreNetUnixRegexEngine.Instance.TryCompileSed("aa"u8, UnixRegexSyntax.Basic,
            mode, default, budget, CancellationToken.None, out var regex));
        var visits = new List<int>();
        byte[] input = [.."éaaa"u8, 0xff, .."aaaa"u8];
        using (regex)
            regex.VisitMatches(input, ref visits, Visit, CancellationToken.None);
        Assert.Equal(stop ? [2] : new[] { 2, 6, 8 }, visits);
        Assert.Equal(0, budget.ReservedBytes);

        bool Visit(ReadOnlySpan<UnixRegexCapture> captures, ref List<int> offsets)
        {
            Assert.Equal(10, captures.Length);
            Assert.True(captures[0].Success);
            Assert.Equal(2, captures[0].ByteLength);
            Assert.False(captures[1..].ContainsAnyExcept(default(UnixRegexCapture)));
            offsets.Add(captures[0].ByteIndex);
            return !stop;
        }
    }

    [Fact]
    public void CancellingALiteralVisitorStopsBeforeTheNextMatch()
    {
        using var cancel = new CancellationTokenSource();
        var budget = new MemoryGovernor(PcreNetUnixRegexEngine.WorkspaceBytes);
        Assert.True(PcreNetUnixRegexEngine.Instance.TryCompile("x"u8, UnixRegexSyntax.Extended,
            UnixRegexTextMode.Utf8, true, budget, cancel.Token, out var regex));
        var visited = 0;
        using (regex)
            Assert.Throws<OperationCanceledException>(() =>
                regex.VisitMatches("xx"u8.ToArray(), ref visited, Visit, cancel.Token));
        Assert.Equal(1, visited);
        Assert.Equal(0, budget.ReservedBytes);

        bool Visit(ReadOnlySpan<UnixRegexCapture> captures, ref int count)
        {
            count++;
            cancel.Cancel();
            return true;
        }
    }

    [Theory]
    [InlineData(UnixRegexSyntax.Basic, @"\(a\)\|\(aa\)")]
    [InlineData(UnixRegexSyntax.Extended, "(a)|(aa)")]
    public void ProviderReturnsLongestCapturesAtTheLeftmostPosition(UnixRegexSyntax syntax, string pattern)
    {
        var budget = new MemoryGovernor(PcreNetUnixRegexEngine.WorkspaceBytes);
        Assert.True(PcreNetUnixRegexEngine.Instance.TryCompile(System.Text.Encoding.UTF8.GetBytes(pattern),
            syntax, UnixRegexTextMode.Utf8, true, budget, CancellationToken.None, out var regex));
        var visits = 0;
        using (regex)
            regex.VisitMatches("éaaa"u8.ToArray(), ref visits, Visit, CancellationToken.None);
        Assert.Equal(1, visits);
        Assert.Equal(0, budget.ReservedBytes);

        static bool Visit(ReadOnlySpan<UnixRegexCapture> captures, ref int visits)
        {
            visits++;
            Assert.Equal(new UnixRegexCapture(true, 2, 2), captures[0]);
            Assert.False(captures[1].Success);
            Assert.Equal(captures[0], captures[2]);
            return false;
        }
    }

    [Theory]
    [InlineData(UnixRegexTextMode.Utf8, new[] { 0, 2 })]
    [InlineData(UnixRegexTextMode.Bytes, new[] { 0, 1, 2 })]
    public void ProviderAdvancesAfterEmptyAlternativesInItsSelectedMode(UnixRegexTextMode mode, int[] expected)
    {
        var budget = new MemoryGovernor(PcreNetUnixRegexEngine.WorkspaceBytes);
        Assert.True(PcreNetUnixRegexEngine.Instance.TryCompile("|a"u8, UnixRegexSyntax.Extended, mode,
            true, budget, CancellationToken.None, out var regex));
        var matches = new List<int>();
        using (regex)
            regex.VisitMatches("é"u8.ToArray(), ref matches, Visit, CancellationToken.None);
        Assert.Equal(expected, matches);

        static bool Visit(ReadOnlySpan<UnixRegexCapture> captures, ref List<int> offsets)
        {
            offsets.Add(captures[0].ByteIndex);
            return true;
        }
    }
}
