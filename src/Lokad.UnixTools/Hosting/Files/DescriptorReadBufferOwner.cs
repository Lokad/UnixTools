using System;
using System.Threading;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Hosting.Files;

/// <summary>Reusable ownership state for one descriptor's successive byte-buffer borrows.</summary>
/// <remarks>
/// The descriptor serializes Borrow with its other operations. Consumers must release each borrow
/// before another operation. The generation prevents a stale copy from advancing or releasing a later read.
/// The commit callback synchronously advances the descriptor by the marked count, without I/O.
/// </remarks>
/// <param name="commit">Commits a consumed prefix to the descriptor.</param>
/// <param name="memoryBudget">Funds copies retained from reusable storage.</param>
/// <param name="position">Reads a foreign descriptor's cursor, or null to track it here.</param>
/// <param name="retain">Retains a prefix through the foreign owner, or null to copy reusable storage here.</param>
public sealed class DescriptorReadBufferOwner(Action<int> commit, IMemoryBudget memoryBudget,
    Func<long>? position, Func<int, ReadOnlyMemory<byte>>? retain)
{
    public DescriptorReadBufferOwner(Action<int> commit, IMemoryBudget memoryBudget)
        : this(commit, memoryBudget, null, null) { }

    private readonly Lock _gate = new();
    private long _generation;
    private bool _released = true;
    private int _consumed;
    private long _position;
    private Action? _release;

    /// <summary>The current cursor, optionally shared with a foreign descriptor owner.</summary>
    public long Position => position?.Invoke() ?? _position;
    public IMemoryBudget MemoryBudget => memoryBudget;
    public bool WasRetained { get; private set; }

    /// <summary>Exposes one bounded window; the supplied outcome must describe its exact length.</summary>
    /// <param name="canRetain">Whether the offered memory remains immutable after disposal and descriptor closure.</param>
    /// <param name="content">The input byte content.</param>
    /// <param name="result">The outcome describing the supplied byte buffer.</param>
    public DescriptorReadBuffer Borrow(ReadOnlyMemory<byte> content, ByteReadResult result, bool canRetain)
    {
        if (content.Length != result.BytesRead)
            throw new ArgumentException("The read outcome must describe the offered bytes.", nameof(result));
        lock (_gate)
        {
            if (!_released)
                throw new InvalidOperationException("The preceding read buffer is still borrowed.");
            _released = false;
            _consumed = 0;
            WasRetained = false;
            return new DescriptorReadBuffer(this, ++_generation, content, result, canRetain);
        }
    }

    /// <summary>Invalidates read continuations when a serialized write advances the shared cursor.</summary>
    public void AdvancePosition(int count) => _position += count;

    internal ReadOnlyMemory<byte> Retain(long generation, ReadOnlyMemory<byte> content)
    {
        Validate(generation);
        if (retain is not null)
            return retain(content.Length);
        var copy = ScopedMemory.Allocate(content.Length, memoryBudget);
        content.CopyTo(copy);
        return copy;
    }

    public void Validate(long generation)
    {
        if (generation != _generation || _released)
            throw new ObjectDisposedException(nameof(DescriptorReadBuffer));
    }

    public void MarkRetained(long generation)
    {
        Validate(generation);
        WasRetained = true;
    }

    public void Consume(long generation, int byteCount)
    {
        lock (_gate)
        {
            Validate(generation);
            if (byteCount < _consumed)
                throw new ArgumentOutOfRangeException(nameof(byteCount));
            _consumed = byteCount;
        }
    }

    public void ReleaseWith(long generation, Action release)
    {
        lock (_gate)
        {
            Validate(generation);
            _release += release;
        }
    }

    public void Release(long generation)
    {
        Action? release;
        int consumed;
        lock (_gate)
        {
            if (generation != _generation || _released)
                return;
            _released = true;
            consumed = _consumed;
            release = _release;
            _release = null;
        }
        try
        {
            commit(consumed);
            AdvancePosition(consumed);
        }
        finally
        {
            release?.Invoke();
        }
    }
}
