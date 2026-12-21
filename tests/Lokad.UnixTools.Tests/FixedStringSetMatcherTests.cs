using System.Text;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class FixedStringSetMatcherTests
{
    [Theory]
    [InlineData("abcde--c", false, true)]
    [InlineData("abcdef", true, false)]
    public void BoundedSearchPreservesEarlierStartsAndWordBoundaries(string content, bool wordMatch, bool expected)
    {
        using var matcher = new FixedStringSetMatcher(
            ["c"u8.ToArray(), "abcde"u8.ToArray()],
            ignoreCase: false,
            detectUnicodeFallback: false,
            CancellationToken.None);
        matcher.BeginSearch(Encoding.UTF8.GetBytes(content), wordMatch ? LiteralBoundary.Word : LiteralBoundary.None,
            includeTerminalEmpty: false, CancellationToken.None);

        Assert.Equal(expected, matcher.TryFindNext(new MatchStartLimit(0), out var start, out var length));
        if (expected)
        {
            Assert.Equal(0, start);
            Assert.Equal(5, length);
        }
        Assert.False(matcher.TryFindNext(new MatchStartLimit(0), out _, out _));
    }

    [Fact]
    public void EnumeratesLeftmostNonOverlappingMatches()
    {
        using var matcher = new FixedStringSetMatcher(
            ["c"u8.ToArray(), "abcde"u8.ToArray(), "de"u8.ToArray()],
            ignoreCase: false,
            detectUnicodeFallback: false,
            CancellationToken.None);
        matcher.BeginSearch(
            "abcde--de"u8.ToArray(),
            LiteralBoundary.None,
            includeTerminalEmpty: false,
            CancellationToken.None);

        Assert.True(matcher.TryFindNext(MatchStartLimit.Unbounded, out var firstStart, out var firstLength));
        Assert.Equal(0, firstStart);
        Assert.Equal(5, firstLength);
        Assert.True(matcher.TryFindNext(MatchStartLimit.Unbounded, out var secondStart, out var secondLength));
        Assert.Equal(7, secondStart);
        Assert.Equal(2, secondLength);
        Assert.False(matcher.TryFindNext(MatchStartLimit.Unbounded, out _, out _));
    }

    [Fact]
    public void SameStartUsesPatternOrder()
    {
        using var matcher = new FixedStringSetMatcher(
            ["ab"u8.ToArray(), "abc"u8.ToArray()],
            ignoreCase: false,
            detectUnicodeFallback: false,
            CancellationToken.None);
        matcher.BeginSearch(
            "abc"u8.ToArray(),
            LiteralBoundary.None,
            includeTerminalEmpty: false,
            CancellationToken.None);

        Assert.True(matcher.TryFindNext(MatchStartLimit.Unbounded, out var matchStart, out var matchLength));
        Assert.Equal(0, matchStart);
        Assert.Equal(2, matchLength);
        Assert.False(matcher.TryFindNext(MatchStartLimit.Unbounded, out _, out _));
    }

    [Fact]
    public void ReusesOversizedSparseStorageAcrossDenseLines()
    {
        var longPattern = new byte[65_537];
        Array.Fill(longPattern, (byte)'a');
        var content = new byte[70_000];
        Array.Fill(content, (byte)'a');
        using var matcher = new FixedStringSetMatcher(
            [longPattern, "a"u8.ToArray()],
            ignoreCase: false,
            detectUnicodeFallback: false,
            CancellationToken.None);

        var firstSearchAllocations = MeasureSearchAllocations();
        var secondSearchAllocations = MeasureSearchAllocations();

        Assert.True(firstSearchAllocations > 1_000_000);
        Assert.True(
            secondSearchAllocations < firstSearchAllocations / 10,
            $"Expected sparse storage reuse, allocated {secondSearchAllocations:N0} after {firstSearchAllocations:N0} bytes.");

        long MeasureSearchAllocations()
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            matcher.BeginSearch(
                content,
                LiteralBoundary.None,
                includeTerminalEmpty: false,
                CancellationToken.None);
            while (matcher.TryFindNext(MatchStartLimit.Unbounded, out _, out _))
            {
            }

            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    [Fact]
    public void ObservesCancellationAfterSearchStarts()
    {
        using var matcher = new FixedStringSetMatcher(
            ["absent"u8.ToArray(), "later"u8.ToArray()],
            ignoreCase: false,
            detectUnicodeFallback: false,
            CancellationToken.None);
        using var cts = new CancellationTokenSource();
        matcher.BeginSearch(
            new byte[1024 * 1024],
            LiteralBoundary.None,
            includeTerminalEmpty: false,
            cts.Token);

        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() => matcher.TryFindNext(MatchStartLimit.Unbounded, out _, out _));
    }

    [Fact]
    public void ObservesCancellationBeforeCompilationStarts()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() => new FixedStringSetMatcher(
            ["absent"u8.ToArray(), "later"u8.ToArray()],
            ignoreCase: false,
            detectUnicodeFallback: false,
            cts.Token));
    }

    [Fact]
    public void CompilesLargeUniquePatternSet()
    {
        const int PatternCount = 65_536;
        var patterns = new ReadOnlyMemory<byte>[PatternCount];
        for (var index = 0; index < patterns.Length; index++)
        {
            patterns[index] = new byte[]
            {
                (byte)((index >> 12 & 0x0F) + 1),
                (byte)((index >> 8 & 0x0F) + 1),
                (byte)((index >> 4 & 0x0F) + 1),
                (byte)((index & 0x0F) + 1)
            };
        }

        using var matcher = new FixedStringSetMatcher(
            patterns,
            ignoreCase: false,
            detectUnicodeFallback: false,
            CancellationToken.None);

        Assert.True(matcher.IsMatch(patterns[^1], wordMatch: false, out _, CancellationToken.None));
    }

    [Fact]
    public void BooleanSearchAvoidsOccurrenceStorage()
    {
        var longPattern = new byte[65_537];
        Array.Fill(longPattern, (byte)'a');
        longPattern[^1] = (byte)'b';
        var content = new byte[70_000];
        Array.Fill(content, (byte)'a');
        "needle"u8.CopyTo(content.AsSpan(content.Length - "needle"u8.Length));
        using var matcher = new FixedStringSetMatcher(
            [longPattern, "needle"u8.ToArray()],
            ignoreCase: false,
            detectUnicodeFallback: false,
            CancellationToken.None);

        Assert.True(matcher.IsMatch(content, wordMatch: false, out _, CancellationToken.None));

        // Check unused occurrence storage directly: runtime allocations can upset a zero-byte
        // budget, while pooled or warmed-up storage can hide an occurrence-search regression.
        var pendingStorage = typeof(FixedStringSetMatcher).GetField(
            "_pendingStorage",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(pendingStorage);
        Assert.Equal(
            Activator.CreateInstance(pendingStorage.FieldType),
            pendingStorage.GetValue(matcher));
    }

    [Fact]
    public void StopsCompilingAfterFirstEmptyPattern()
    {
        const int PatternCount = 32_768;
        using (var warmup = new FixedStringSetMatcher(
                   [ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty],
                   ignoreCase: false,
                   detectUnicodeFallback: false,
                   CancellationToken.None))
        {
            Assert.True(warmup.IsMatch("x"u8.ToArray(), wordMatch: false, out _, CancellationToken.None));
        }

        var patterns = new ReadOnlyMemory<byte>[PatternCount];
        var unreachablePattern = (ReadOnlyMemory<byte>)new byte[1_024];
        for (var index = 1; index < patterns.Length; index++)
            patterns[index] = unreachablePattern;
        var before = GC.GetAllocatedBytesForCurrentThread();
        using var matcher = new FixedStringSetMatcher(
            patterns,
            ignoreCase: false,
            detectUnicodeFallback: false,
            CancellationToken.None);
        var allocations = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(matcher.IsMatch("x"u8.ToArray(), wordMatch: false, out _, CancellationToken.None));
        Assert.True(
            allocations < 50_000,
            $"Expected compilation to stop at the first empty pattern, allocated {allocations:N0} bytes.");
    }

    [Fact]
    public void DoesNotRetainEquivalentTerminalPatterns()
    {
        const int PatternCount = 32_768;
        using (var warmup = new FixedStringSetMatcher(
                   ["A"u8.ToArray(), "a"u8.ToArray()],
                   ignoreCase: true,
                   detectUnicodeFallback: false,
                   CancellationToken.None))
        {
            Assert.True(warmup.IsMatch(
                "a"u8.ToArray(),
                wordMatch: false,
                out _,
                CancellationToken.None));
        }

        var upper = (ReadOnlyMemory<byte>)"A"u8.ToArray();
        var lower = (ReadOnlyMemory<byte>)"a"u8.ToArray();
        var patterns = new ReadOnlyMemory<byte>[PatternCount];
        for (var index = 0; index < patterns.Length; index++)
            patterns[index] = (index & 1) == 0 ? upper : lower;

        var before = GC.GetAllocatedBytesForCurrentThread();
        using var matcher = new FixedStringSetMatcher(
            patterns,
            ignoreCase: true,
            detectUnicodeFallback: false,
            CancellationToken.None);
        var allocations = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(matcher.IsMatch(
            "a"u8.ToArray(),
            wordMatch: false,
            out _,
            CancellationToken.None));
        Assert.True(
            allocations < 50_000,
            $"Expected one normalized terminal, allocated {allocations:N0} bytes.");
    }

    [Fact]
    public void BooleanSearchAppliesWordConstraints()
    {
        using var matcher = new FixedStringSetMatcher(
            ["first"u8.ToArray(), "second"u8.ToArray()],
            ignoreCase: false,
            detectUnicodeFallback: false,
            CancellationToken.None);

        Assert.False(matcher.IsMatch(
            "firstx xsecond"u8.ToArray(),
            wordMatch: true,
            out _,
            CancellationToken.None));
        Assert.True(matcher.IsMatch(
            "firstx second"u8.ToArray(),
            wordMatch: true,
            out _,
            CancellationToken.None));
    }

    [Fact]
    public void BooleanSearchDetectsUnicodeDuringPrimaryScan()
    {
        using var matcher = new FixedStringSetMatcher(
            ["needle"u8.ToArray()],
            ignoreCase: false,
            detectUnicodeFallback: true,
            CancellationToken.None);

        Assert.False(matcher.IsMatch(
            "plain text"u8.ToArray(),
            wordMatch: true,
            out var asciiFallbackStart,
            CancellationToken.None));
        Assert.Equal(-1, asciiFallbackStart);

        Assert.False(matcher.IsMatch(
            Encoding.UTF8.GetBytes("é plain text"),
            wordMatch: true,
            out var unrelatedUnicodeFallbackStart,
            CancellationToken.None));
        Assert.Equal(-1, unrelatedUnicodeFallbackStart);

        Assert.False(matcher.IsMatch(
            Encoding.UTF8.GetBytes("éneedle"),
            wordMatch: true,
            out var unicodeFallbackStart,
            CancellationToken.None));
        Assert.Equal(2, unicodeFallbackStart);

        using var insensitiveMatcher = new FixedStringSetMatcher(
            ["needle"u8.ToArray()],
            ignoreCase: true,
            detectUnicodeFallback: true,
            CancellationToken.None);
        Assert.False(insensitiveMatcher.IsMatch(
            Encoding.UTF8.GetBytes("é plain text"),
            wordMatch: false,
            out var insensitiveFallbackStart,
            CancellationToken.None));
        Assert.Equal(0, insensitiveFallbackStart);

        var lateUnicode = Encoding.UTF8.GetBytes($"{new string('x', 1_000)}K");
        Assert.False(insensitiveMatcher.IsMatch(
            lateUnicode,
            wordMatch: false,
            out var lateUnicodeFallbackStart,
            CancellationToken.None));
        Assert.Equal(995, lateUnicodeFallbackStart);
    }
}
