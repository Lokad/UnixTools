using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed class ByteGlobMatcherTests
{
    [Fact]
    public void CompiledPatternOwnsItsTables()
    {
        var original = ByteGlobMatcher.Compile("**/[a-c]"u8.ToArray(), ByteGlobSeparatorMode.RequireGlobStar);
        var tokens = original.Tokens;
        var ranges = original.Ranges;
        var segments = original.Segments;
        var copy = new ByteGlobPattern(tokens, ranges, segments, false, false, false);
        Array.Clear(tokens);
        Array.Clear(ranges);
        Array.Clear(segments);
        Array.Clear(copy.Tokens);
        Array.Clear(copy.Ranges);
        Array.Clear(copy.Segments);

        foreach (var pattern in new[] { original, copy })
        {
            Assert.True(ByteGlobMatcher.IsMatch(pattern, "dir/b"u8, ByteGlobCaseSensitivity.Sensitive,
                ByteGlobSeparatorMode.RequireGlobStar));
            Assert.False(ByteGlobMatcher.IsMatch(pattern, "dir/z"u8, ByteGlobCaseSensitivity.Sensitive,
                ByteGlobSeparatorMode.RequireGlobStar));
            Assert.True(pattern.SegmentSpan[0].IsGlobStar);
            Assert.Equal(ByteGlobTokenKind.Bracket, pattern.TokenSpan[1].Kind);
            Assert.Equal(new ByteGlobRange((byte)'a', (byte)'c'), pattern.RangeSpan[0]);
        }
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(0, -1)]
    [InlineData(1, 1)]
    [InlineData(1, int.MaxValue)]
    public void RejectsReferencesOutsideOwnedTables(int start, int count)
    {
        ByteGlobToken[] tokens = [new(ByteGlobTokenKind.Bracket, 0, start, count, false)];
        ByteGlobRange[] ranges = [new(0, 1)];
        ByteGlobSegment[] segments = [new(start, count, false)];
        Assert.Throws<ArgumentException>("tokens", () =>
            new ByteGlobPattern(tokens, ranges, Array.Empty<ByteGlobSegment>(), true, false, false));
        Assert.Throws<ArgumentException>("segments", () =>
            new ByteGlobPattern(new ByteGlobToken[1], ranges, segments, false, false, false));
    }
}
