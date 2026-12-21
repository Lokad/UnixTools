namespace Lokad.UnixTools.Tests;

internal sealed class OutputSearchStream(byte[] content, bool failOnClose) : MemoryStream(content)
{
    public int ReadCount { get; private set; }
    public int CloseCount { get; private set; }
    public int CancelledReadCount { get; private set; }
    public Task ReadGate { get; init; } = Task.CompletedTask;
    public TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
    {
        ReadCount++;
        ReadStarted.TrySetResult();
        try
        {
            await ReadGate.WaitAsync(cancellationToken);
            return await base.ReadAsync(buffer, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            CancelledReadCount++;
            throw;
        }
    }

    protected override void Dispose(bool disposing)
    {
        CloseCount++;
        base.Dispose(disposing);
        if (failOnClose)
            throw new IOException("close failed");
    }
}
