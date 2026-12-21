using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Helpers;

/// <summary>Bounds speculative snapshot loads while one caller selects and consumes results in order.</summary>
/// <remarks>
/// Completed results retain their slots and byte reservations until released. Only the caller mutates
/// the window; loading performs no matching or reporting. Disposal cancels, observes and discards every
/// unselected result, including successful opens that must be closed. Memory refusal fails the command;
/// other speculative failures stay unreported.
/// </remarks>
internal sealed class FileReadAhead<T> : IAsyncDisposable
{
    internal const int MaximumFiles = 4;
    internal const long MaximumFileBytes = 1024 * 1024;

    private readonly CancellationTokenSource _cancellation;
    private readonly Func<FileSnapshot, CancellationToken, Task<T>> _load;
    private readonly Func<T, Task> _discard;
    private readonly Action<long> _reserve;
    private readonly Action<long> _release;
    private readonly Dictionary<int, (Task<T> Task, long Bytes)> _pending = [];

    public FileReadAhead(Func<FileSnapshot, CancellationToken, Task<T>> load,
        Func<T, Task> discard, Action<long> reserve, Action<long> release, CancellationToken cancellationToken)
    {
        _load = load;
        _discard = discard;
        _reserve = reserve;
        _release = release;
        _cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    }

    public int Count => _pending.Count;

    public static bool CanLoad(FileSnapshot snapshot) =>
        !snapshot.IsBuffered && snapshot.Size is < MaximumFileBytes;

    public void Add(int index, FileSnapshot snapshot)
    {
        if (Count >= MaximumFiles || !CanLoad(snapshot) || snapshot.Size is not { } bytes || _pending.ContainsKey(index))
            throw new InvalidOperationException("The snapshot exceeds the read-ahead window.");
        _reserve(bytes);
        try
        {
            _pending.Add(index, (_load(snapshot, _cancellation.Token), bytes));
        }
        catch
        {
            _release(bytes);
            throw;
        }
    }

    public bool TryGetValue(int index, [NotNullWhen(true)] out Task<T>? task)
    {
        var found = _pending.TryGetValue(index, out var entry);
        task = entry.Task;
        return found;
    }

    /// <summary>Retires a selected result after its caller has taken responsibility for cleanup.</summary>
    public void Release(int index)
    {
        if (_pending.Remove(index, out var entry))
            _release(entry.Bytes);
    }

    public async ValueTask DisposeAsync()
    {
        ExceptionDispatchInfo? refusal = null;
        try
        {
            _cancellation.Cancel();
        }
        catch (AggregateException)
        {
            // Unselected provider callbacks must not replace the selected command result.
        }
        finally
        {
            foreach (var entry in _pending.Values)
            {
                try
                {
                    await _discard(await entry.Task.ConfigureAwait(false)).ConfigureAwait(false);
                }
                catch (MemoryBudgetExceededException exception)
                {
                    refusal ??= ExceptionDispatchInfo.Capture(exception);
                }
                catch
                {
                    // An unselected load or cleanup must not replace the selected command result.
                }
                _release(entry.Bytes);
            }
            _pending.Clear();
            _cancellation.Dispose();
        }
        refusal?.Throw();
    }
}
