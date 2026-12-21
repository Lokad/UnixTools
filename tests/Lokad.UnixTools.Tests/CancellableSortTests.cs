using Lokad.UnixTools.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed class CancellableSortTests
{
    [Fact]
    public void CancellationDuringComparisonRetainsTheOriginalToken()
    {
        using var source = new CancellationTokenSource();
        var values = new List<int> { 3, 1, 2 };
        var calls = 0;
        var error = Assert.Throws<OperationCanceledException>(() =>
            values.SortWithCancellation((left, right) =>
            {
                calls++;
                source.Cancel();
                return left.CompareTo(right);
            }, source.Token));

        Assert.Equal(source.Token, error.CancellationToken);
        Assert.Equal(1, calls);
    }
}
