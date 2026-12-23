using IShellPipeMonitor = Lokad.Bash.IShellPipeMonitor;
using ShellPipeWaitKind = Lokad.Bash.ShellPipeWaitKind;
using System;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Files;

/// <summary>
/// Serializes operations that target the same descriptor while allowing distinct descriptors to make progress concurrently.
/// </summary>
internal sealed class SynchronizedFileDescriptor(
    IFileDescriptor inner,
    FileTreeAccess? fileTreeAccess,
    IShellPipeMonitor? pipeReader) : IFileDescriptor
{
    internal bool IsPipe => inner is PipeReadDescriptor or PipeWriteDescriptor;

    private static readonly AsyncLocal<ReadCapture?> PendingCapture = new();
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ValueTask<DescriptorWriteResult> WriteAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken) =>
        ExecuteAsync(() => inner.WriteAsync(content, cancellationToken), ShellPipeWaitKind.Read, cancellationToken);

    public ValueTask<DescriptorReadInfo> GetReadInfoAsync(CancellationToken cancellationToken) =>
        ExecuteAsync(() => inner.GetReadInfoAsync(cancellationToken), ShellPipeWaitKind.Read, cancellationToken);

    public ValueTask<DescriptorReadAtResult> ReadAtAsync(long offset, Memory<byte> destination, CancellationToken cancellationToken) =>
        ExecuteAsync(() => inner.ReadAtAsync(offset, destination, cancellationToken), ShellPipeWaitKind.Read, cancellationToken);

    private Action? _releaseRead;
    private Action? _detachRead;
    private int _readContenders;

    // Capture the descriptor that lent the returned buffer through normal host
    // dispatch. The opt-in follows this async read through host decorators.
    internal static async ValueTask<(DescriptorReadBuffer Buffer, SynchronizedFileDescriptor? Descriptor)> ReadDetachableAsync(
        IShellHost host, FileDescriptor descriptor, DescriptorReadRequest request, CancellationToken cancellationToken)
    {
        var previous = PendingCapture.Value;
        var capture = new ReadCapture();
        PendingCapture.Value = capture;
        try
        {
            var read = await host.ReadAsync(descriptor, request, cancellationToken).ConfigureAwait(false);
            return (read, ReferenceEquals(read.Position.Owner, capture.Owner) ? capture.Descriptor : null);
        }
        finally { PendingCapture.Value = previous; }
    }

    // The borrower already owns a stable copy and can commit its read-ahead
    // synchronously. The first operation waiting on the gate can end the borrow.
    internal void DetachReadOnContention(Action detach)
    {
        Interlocked.Exchange(ref _detachRead, detach);
        if (Volatile.Read(ref _readContenders) != 0)
            DetachRead();
    }

    public async ValueTask<DescriptorReadBuffer> ReadAsync(DescriptorReadRequest request, CancellationToken cancellationToken)
    {
        await EnterAsync(ShellPipeWaitKind.Read, cancellationToken).ConfigureAwait(false);
        try
        {
            var read = await inner.ReadAsync(request, cancellationToken).ConfigureAwait(false);
            if (read.HasOwner)
            {
                read.ReleaseWith(_releaseRead ??= ReleaseReadGate);
                if (PendingCapture.Value is { } capture)
                {
                    capture.Owner = read.Position.Owner;
                    capture.Descriptor = this;
                }
            }
            else
                _gate.Release();
            return read;
        }
        catch
        {
            _gate.Release();
            throw;
        }

        void ReleaseReadGate()
        {
            Interlocked.Exchange(ref _detachRead, null);
            _gate.Release();
        }
    }

    private void DetachRead() => Interlocked.Exchange(ref _detachRead, null)?.Invoke();

    private sealed class ReadCapture
    {
        public DescriptorReadBufferOwner? Owner { get; set; }
        public SynchronizedFileDescriptor? Descriptor { get; set; }
    }

    public ValueTask<bool> CloseAsync(CancellationToken cancellationToken)
    {
        return ExecuteAsync(CloseInnerAsync, ShellPipeWaitKind.CloseReader, cancellationToken);

        async ValueTask<bool> CloseInnerAsync()
        {
            if (fileTreeAccess == null)
                return await inner.CloseAsync(cancellationToken).ConfigureAwait(false);

            return await fileTreeAccess.ExecuteAsync(
                    () => inner.CloseAsync(cancellationToken).AsTask(),
                    cancellationToken)
                .ConfigureAwait(false);
        }
    }

    public ValueTask<FileContentSource> GetFinalValue(CancellationToken cancellationToken) =>
        ExecuteAsync(() => inner.GetFinalValue(cancellationToken), ShellPipeWaitKind.Read, cancellationToken);

    private async ValueTask<T> ExecuteAsync<T>(
        Func<ValueTask<T>> operation,
        ShellPipeWaitKind waitKind,
        CancellationToken cancellationToken)
    {
        await EnterAsync(waitKind, cancellationToken).ConfigureAwait(false);
        try
        {
            return await operation().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async ValueTask EnterAsync(ShellPipeWaitKind waitKind, CancellationToken cancellationToken)
    {
        var enter = _gate.WaitAsync(cancellationToken);
        if (enter.IsCompleted)
        {
            await enter.ConfigureAwait(false);
            return;
        }

        Interlocked.Increment(ref _readContenders);
        try
        {
            if (!enter.IsCompleted)
                DetachRead();
            // Aliases share this gate. Waiting behind another pipe read is passive.
            using (enter.IsCompleted ? null : pipeReader?.BeginRead(waitKind))
                await enter.ConfigureAwait(false);
        }
        finally { Interlocked.Decrement(ref _readContenders); }
    }
}
