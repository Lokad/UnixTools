using System;
using System.Buffers;
using System.Runtime.CompilerServices;

namespace Lokad.UnixTools.Helpers;

/// <summary>Provides growable temporary array storage backed by an <see cref="ArrayPool{T}"/>.</summary>
internal struct PooledArrayBuilder<T> : IDisposable
{
    private T[]? _items;

    public PooledArrayBuilder(int initialCapacity)
    {
        if (initialCapacity <= 0)
            throw new ArgumentOutOfRangeException(nameof(initialCapacity));

        _items = ArrayPool<T>.Shared.Rent(initialCapacity);
        Count = 0;
    }

    public int Count { get; private set; }

    public ReadOnlySpan<T> WrittenSpan => GetItems().AsSpan(0, Count);

    public ref T this[int index]
    {
        get
        {
            if ((uint)index >= (uint)Count)
                throw new ArgumentOutOfRangeException(nameof(index));

            var items = _items
                        ?? throw new ObjectDisposedException(nameof(PooledArrayBuilder<T>));
            return ref items[index];
        }
    }

    public void Add(T item)
    {
        EnsureCapacity(checked(Count + 1));
        var items = GetItems();

        items[Count++] = item;
    }

    public void Add(ReadOnlySpan<T> items)
    {
        if (items.IsEmpty)
            return;

        EnsureCapacity(checked(Count + items.Length));
        items.CopyTo(GetItems().AsSpan(Count));
        Count += items.Length;
    }

    public void AddRepeated(T item, int count)
    {
        if (count < 0)
            throw new ArgumentOutOfRangeException(nameof(count));
        if (count == 0)
            return;

        EnsureCapacity(checked(Count + count));
        GetItems().AsSpan(Count, count).Fill(item);
        Count += count;
    }

    public void Dispose()
    {
        if (_items is not { } items)
            return;

        _items = null;
        Return(items, Count);
        Count = 0;
    }

    private void EnsureCapacity(int requiredCapacity)
    {
        var items = GetItems();
        if (requiredCapacity <= items.Length)
            return;

        var resizedCapacity = checked(items.Length * 2);
        if (resizedCapacity < requiredCapacity)
            resizedCapacity = requiredCapacity;
        var resized = ArrayPool<T>.Shared.Rent(resizedCapacity);
        items.AsSpan(0, Count).CopyTo(resized);
        Return(items, Count);
        _items = resized;
    }

    private T[] GetItems() =>
        _items ?? throw new ObjectDisposedException(nameof(PooledArrayBuilder<T>));

    private static void Return(T[] items, int count)
    {
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>())
            items.AsSpan(0, count).Clear();
        ArrayPool<T>.Shared.Return(items);
    }
}
