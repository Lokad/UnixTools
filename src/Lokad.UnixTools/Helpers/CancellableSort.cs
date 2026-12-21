namespace Lokad.UnixTools.Helpers;

internal static class CancellableSort
{
    // List<T>.Sort wraps exceptions from its comparer. Preserve cancellation through
    // this boundary, including the original token and stack.
    internal static void SortWithCancellation<T>(this List<T> values, Comparison<T> compare, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            values.Sort((left, right) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                return compare(left, right);
            });
        }
        catch (InvalidOperationException exception) when (exception.InnerException is OperationCanceledException cancelled)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(cancelled);
        }
        cancellationToken.ThrowIfCancellationRequested();
    }
}
