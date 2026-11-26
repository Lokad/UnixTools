using Lokad.ContentAddr;

namespace Lokad.UnixTools.Tests;

internal sealed class ObservedBlob(IReadBlobRef inner, bool delayOpen) : IReadBlobRef
{
    private int _openCount;
    private int _cancelledOpenCount;
    public int OpenCount => Volatile.Read(ref _openCount);
    public int CancelledOpenCount => Volatile.Read(ref _cancelledOpenCount);
    public TaskCompletionSource OpenStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Exception? OpenFailure { get; init; }
    public Exception? CancellationFailure { get; init; }
    /// <summary>An owned stream to return instead of opening the blob.</summary>
    public Stream? ContentStream { get; init; }
    public Hash Hash => inner.Hash;
    public Task<bool> ExistsAsync(CancellationToken cancel) => inner.ExistsAsync(cancel);
    public Task<long> GetSizeAsync(CancellationToken cancel) => inner.GetSizeAsync(cancel);

    public Task<IReadOnlyList<Hash>> GetReferencesAsync(CancellationToken cancel) =>
        inner.GetReferencesAsync(cancel);

    public async Task<Stream> OpenAsync(CancellationToken cancel)
    {
        Interlocked.Increment(ref _openCount);
        OpenStarted.TrySetResult();
        if (OpenFailure is { } failure)
            throw failure;
        if (delayOpen)
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = cancel.Register(() =>
            {
                completion.TrySetCanceled(cancel);
                if (CancellationFailure is { } cancellationFailure)
                    throw cancellationFailure;
            });
            try
            {
                await completion.Task;
            }
            catch (OperationCanceledException)
            {
                Interlocked.Increment(ref _cancelledOpenCount);
                throw;
            }
        }

        return ContentStream ?? await inner.OpenAsync(cancel);
    }
}
