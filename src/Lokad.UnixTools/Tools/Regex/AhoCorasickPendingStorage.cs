using System;
using System.Buffers;
using System.Numerics;
using System.Threading;

namespace Lokad.UnixTools.Tools;

internal interface IAhoCorasickPendingValue
{
    int TerminalIndex { get; }
}

/// <summary>
/// Retains the leftmost pending Aho-Corasick candidate for each input position.
/// </summary>
internal struct AhoCorasickPendingStorage<TValue> : IDisposable
    where TValue : struct, IAhoCorasickPendingValue
{
    private const int CancellationPollingInterval = 4_096;
    private const int InitialDenseCapacity = 256;
    private const int MaximumDenseCapacity = 65_536;
    private const int MaximumRetainedSparseCount = 4_096;
    private const int SparseReleaseDelaySearches = 8;

    private DenseEntry[]? _denseEntries;
    private SparseStorage? _sparseStorage;
    private AhoCorasickTerminalPattern[]? _terminalPatterns;
    private int _denseMask;
    private int _generation;
    private int _earliestStart;
    private int _latestStart;
    private int _maximumCapacity;
    private int _maximumSparseCount;
    private int _sparseIdleSearchCount;
    private bool _useSparse;
    private bool _sparseWasOversized;
    private CancellationToken _cancellationToken;

    internal readonly bool HasStorage => _denseEntries != null || _sparseStorage != null;

    public void Reset(
        int maximumCapacity,
        AhoCorasickTerminalPattern[] terminalPatterns,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _maximumCapacity = maximumCapacity;
        _terminalPatterns = terminalPatterns;
        _cancellationToken = cancellationToken;
        _useSparse = maximumCapacity > MaximumDenseCapacity;
        if (_maximumSparseCount > MaximumRetainedSparseCount)
        {
            _sparseWasOversized = true;
            _sparseIdleSearchCount = 0;
        }
        else if (_sparseWasOversized)
        {
            _sparseIdleSearchCount++;
        }

        if (_sparseWasOversized
            && _sparseIdleSearchCount >= SparseReleaseDelaySearches)
        {
            _sparseStorage?.Dispose();
            _sparseStorage = null;
            _sparseWasOversized = false;
            _sparseIdleSearchCount = 0;
        }
        if (_useSparse)
        {
            (_sparseStorage ??= new SparseStorage()).Reset(
                terminalPatterns,
                cancellationToken);
            ReturnDenseStorage();
        }
        else
        {
            var requiredDenseCapacity = Math.Min(maximumCapacity, InitialDenseCapacity);
            if (_denseEntries != null)
            {
                var logicalCapacity = _denseMask + 1;
                var retainedCapacity = Math.Max(
                    InitialDenseCapacity,
                    (long)_maximumCapacity * 2);
                if (logicalCapacity < requiredDenseCapacity
                    || logicalCapacity > retainedCapacity)
                {
                    ReturnDenseStorage();
                }
            }

            if (_denseEntries == null)
            {
                var roundedCapacity = checked(
                    (int)BitOperations.RoundUpToPowerOf2((uint)requiredDenseCapacity));
                _denseEntries = ArrayPool<DenseEntry>.Shared.Rent(roundedCapacity);
                _denseMask = roundedCapacity - 1;
                Array.Clear(_denseEntries);
                _generation = 0;
            }
        }

        _maximumSparseCount = 0;
        if (_generation == int.MaxValue)
        {
            if (_denseEntries != null)
                Array.Clear(_denseEntries);
            _generation = 1;
        }
        else
        {
            _generation++;
        }

        _earliestStart = int.MaxValue;
        _latestStart = -1;
    }

    public void AddOrUpdateMinimum(int start, TValue value)
    {
        var terminalPatterns = _terminalPatterns
                               ?? throw new InvalidOperationException(
                                   "Terminal patterns are unavailable.");
        var priority = terminalPatterns[value.TerminalIndex].AlternativeIndex;
        if (_useSparse)
        {
            var sparseStorage = _sparseStorage
                                ?? throw new InvalidOperationException(
                                    "Sparse pending storage is unavailable.");
            sparseStorage.AddOrUpdateMinimum(start, value);
            _maximumSparseCount = Math.Max(_maximumSparseCount, sparseStorage.Count);
            return;
        }

        if (_earliestStart != int.MaxValue)
        {
            var prospectiveEarliest = Math.Min(_earliestStart, start);
            var prospectiveLatest = Math.Max(_latestStart, start);
            if ((long)prospectiveLatest - prospectiveEarliest > _denseMask)
            {
                var previousEntries = _denseEntries
                                      ?? throw new InvalidOperationException(
                                          "Dense pending storage is unavailable.");
                var requiredCapacity = checked((int)(
                    (long)prospectiveLatest - prospectiveEarliest + 1));
                var currentCapacity = _denseMask + 1;
                var requestedCapacity = checked((int)Math.Min(
                    _maximumCapacity,
                    Math.Max((long)requiredCapacity, (long)currentCapacity * 2)));
                var targetCapacity = checked(
                    (int)BitOperations.RoundUpToPowerOf2((uint)requestedCapacity));
                var resizedMask = targetCapacity - 1;
                var resizedEntries = ArrayPool<DenseEntry>.Shared.Rent(targetCapacity);
                Array.Clear(resizedEntries);
                try
                {
                    var candidatesBeforeCancellationCheck = CancellationPollingInterval;
                    for (var candidateStart = _earliestStart;
                         candidateStart <= _latestStart;
                         candidateStart++)
                    {
                        if (--candidatesBeforeCancellationCheck == 0)
                        {
                            _cancellationToken.ThrowIfCancellationRequested();
                            candidatesBeforeCancellationCheck = CancellationPollingInterval;
                        }

                        var previousEntry = previousEntries[candidateStart & _denseMask];
                        if (previousEntry.Generation == _generation)
                            resizedEntries[candidateStart & resizedMask] = previousEntry;
                    }
                }
                catch
                {
                    ArrayPool<DenseEntry>.Shared.Return(resizedEntries);
                    throw;
                }

                ArrayPool<DenseEntry>.Shared.Return(previousEntries);
                _denseEntries = resizedEntries;
                _denseMask = resizedMask;
            }
        }

        var denseEntries = _denseEntries
                           ?? throw new InvalidOperationException(
                               "Dense pending storage is unavailable.");
        ref var entry = ref denseEntries[start & _denseMask];
        if (entry.Generation != _generation)
        {
            entry = new DenseEntry(_generation, value);
            _earliestStart = Math.Min(_earliestStart, start);
            _latestStart = Math.Max(_latestStart, start);
            return;
        }

        if (priority < terminalPatterns[entry.Value.TerminalIndex].AlternativeIndex)
            entry.Value = value;
    }

    public bool TryPeek(out int start, out TValue value)
    {
        if (_useSparse)
        {
            var sparseStorage = _sparseStorage
                                ?? throw new InvalidOperationException(
                                    "Sparse pending storage is unavailable.");
            return sparseStorage.TryPeek(out start, out value);
        }

        if (_earliestStart == int.MaxValue)
        {
            start = 0;
            value = default;
            return false;
        }

        var denseEntries = _denseEntries
                           ?? throw new InvalidOperationException(
                               "Dense pending storage is unavailable.");
        var entry = denseEntries[_earliestStart & _denseMask];
        if (entry.Generation != _generation)
            throw new InvalidOperationException("The earliest pending candidate is unavailable.");

        start = _earliestStart;
        value = entry.Value;
        return true;
    }

    public void Remove(int start)
    {
        if (_useSparse)
        {
            var sparseStorage = _sparseStorage
                                ?? throw new InvalidOperationException(
                                    "Sparse pending storage is unavailable.");
            sparseStorage.Remove(start);
            return;
        }

        var denseEntries = _denseEntries
                           ?? throw new InvalidOperationException(
                               "Dense pending storage is unavailable.");
        ref var entry = ref denseEntries[start & _denseMask];
        if (entry.Generation == _generation)
            entry.Generation = 0;
        if (_earliestStart == start)
            AdvanceEarliestStart(start + 1);
    }

    public void DiscardBefore(int start)
    {
        if (_useSparse)
        {
            var sparseStorage = _sparseStorage
                                ?? throw new InvalidOperationException(
                                    "Sparse pending storage is unavailable.");
            sparseStorage.DiscardBefore(start);
            return;
        }

        if (_earliestStart >= start)
            return;

        var denseEntries = _denseEntries
                           ?? throw new InvalidOperationException(
                               "Dense pending storage is unavailable.");
        var candidatesBeforeCancellationCheck = CancellationPollingInterval;
        for (var candidateStart = _earliestStart;
             candidateStart < start && candidateStart <= _latestStart;
             candidateStart++)
        {
            if (--candidatesBeforeCancellationCheck == 0)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                candidatesBeforeCancellationCheck = CancellationPollingInterval;
            }

            ref var entry = ref denseEntries[candidateStart & _denseMask];
            if (entry.Generation == _generation)
                entry.Generation = 0;
        }

        AdvanceEarliestStart(start);
    }

    public void Dispose()
    {
        ReturnDenseStorage();
        _sparseStorage?.Dispose();
        _sparseStorage = null;
        _terminalPatterns = null;
        _maximumCapacity = 0;
        _maximumSparseCount = 0;
        _sparseIdleSearchCount = 0;
        _useSparse = false;
        _sparseWasOversized = false;
    }

    private void AdvanceEarliestStart(int start)
    {
        var denseEntries = _denseEntries
                           ?? throw new InvalidOperationException(
                               "Dense pending storage is unavailable.");
        var candidatesBeforeCancellationCheck = CancellationPollingInterval;
        for (var candidateStart = start;
             candidateStart <= _latestStart;
             candidateStart++)
        {
            if (--candidatesBeforeCancellationCheck == 0)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                candidatesBeforeCancellationCheck = CancellationPollingInterval;
            }

            if (denseEntries[candidateStart & _denseMask].Generation == _generation)
            {
                _earliestStart = candidateStart;
                return;
            }
        }

        _earliestStart = int.MaxValue;
    }

    private void ReturnDenseStorage()
    {
        if (_denseEntries is not { } denseEntries)
            return;

        _denseEntries = null;
        _denseMask = 0;
        ArrayPool<DenseEntry>.Shared.Return(denseEntries);
    }

    private struct DenseEntry(int generation, TValue value)
    {
        public int Generation = generation;

        public TValue Value = value;
    }

    private sealed class SparseStorage : IDisposable
    {
        private const int InitialCapacity = 16;
        private SparseEntry[]? _entries;
        private int[]? _starts;
        private int _generation;
        private int _entryCapacity;
        private int _resizeThreshold;
        private int _startCount;
        private int _usedEntryCount;
        private AhoCorasickTerminalPattern[]? _terminalPatterns;
        private CancellationToken _cancellationToken;

        public int Count { get; private set; }

        public void Reset(
            AhoCorasickTerminalPattern[] terminalPatterns,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _terminalPatterns = terminalPatterns;
            _cancellationToken = cancellationToken;
            Count = 0;
            _startCount = 0;
            _usedEntryCount = 0;
            if (_generation == int.MaxValue)
            {
                if (_entries != null)
                    Array.Clear(_entries);
                _generation = 1;
                return;
            }

            _generation++;
        }

        public void AddOrUpdateMinimum(int start, TValue value)
        {
            var terminalPatterns = _terminalPatterns
                                   ?? throw new InvalidOperationException(
                                       "Terminal patterns are unavailable.");
            var priority = terminalPatterns[value.TerminalIndex].AlternativeIndex;
            if (_entries != null)
            {
                var existingSlot = FindSlot(start, out var exists);
                if (exists)
                {
                    ref var existing = ref _entries[existingSlot];
                    if (priority
                        < terminalPatterns[existing.Value.TerminalIndex].AlternativeIndex)
                        existing.Value = value;
                    return;
                }
            }

            EnsureEntryCapacity();
            var entries = _entries
                          ?? throw new InvalidOperationException(
                              "Sparse pending entries are unavailable.");
            var slot = FindSlot(start, out var found);
            if (found)
                throw new InvalidOperationException("A pending start was inserted twice.");

            if (entries[slot].Generation != -_generation)
                _usedEntryCount++;
            entries[slot] = new SparseEntry(start, value, _generation);
            Count++;
            EnqueueStart(start);

            void EnsureEntryCapacity()
            {
                if (_entries != null && _usedEntryCount + 1 <= _resizeThreshold)
                    return;

                var previousEntries = _entries;
                var previousEntryCapacity = _entryCapacity;
                var previousResizeThreshold = _resizeThreshold;
                var previousUsedEntryCount = _usedEntryCount;
                var requestedCapacity = previousEntries == null
                    ? InitialCapacity
                    : Count + 1 <= _resizeThreshold
                        ? _entryCapacity
                        : checked(_entryCapacity * 2);
                var resizedEntries = ArrayPool<SparseEntry>.Shared.Rent(requestedCapacity);
                resizedEntries.AsSpan(0, requestedCapacity).Clear();
                _entries = resizedEntries;
                _entryCapacity = requestedCapacity;
                _resizeThreshold = Math.Max(1, requestedCapacity * 7 / 10);
                if (previousEntries == null)
                    return;

                var previousCount = Count;
                Count = 0;
                _usedEntryCount = 0;
                try
                {
                    var entriesBeforeCancellationCheck = CancellationPollingInterval;
                    foreach (var entry in previousEntries.AsSpan(0, previousEntryCapacity))
                    {
                        if (--entriesBeforeCancellationCheck == 0)
                        {
                            _cancellationToken.ThrowIfCancellationRequested();
                            entriesBeforeCancellationCheck = CancellationPollingInterval;
                        }

                        if (entry.Generation != _generation)
                            continue;

                        var resizedSlot = FindSlot(entry.Start, out var resizedEntryFound);
                        if (resizedEntryFound)
                        {
                            throw new InvalidOperationException(
                                "Sparse pending entries contain a duplicate start.");
                        }
                        resizedEntries[resizedSlot] = entry;
                        Count++;
                        _usedEntryCount++;
                    }
                }
                catch
                {
                    _entries = previousEntries;
                    _entryCapacity = previousEntryCapacity;
                    _resizeThreshold = previousResizeThreshold;
                    _usedEntryCount = previousUsedEntryCount;
                    Count = previousCount;
                    ArrayPool<SparseEntry>.Shared.Return(resizedEntries);
                    throw;
                }

                ArrayPool<SparseEntry>.Shared.Return(previousEntries);
                if (Count != previousCount)
                {
                    throw new InvalidOperationException(
                        "Sparse pending resizing lost a candidate.");
                }
            }

            void EnqueueStart(int candidateStart)
            {
                EnsureStartCapacity();
                var starts = _starts
                             ?? throw new InvalidOperationException(
                                 "Sparse pending starts are unavailable.");
                var startSlot = _startCount++;
                while (startSlot > 0)
                {
                    var parent = (startSlot - 1) / 2;
                    if (starts[parent] <= candidateStart)
                        break;

                    starts[startSlot] = starts[parent];
                    startSlot = parent;
                }

                starts[startSlot] = candidateStart;

                void EnsureStartCapacity()
                {
                    if (_starts is { } retainedStarts && _startCount < retainedStarts.Length)
                        return;

                    var previousStarts = _starts;
                    var requestedStartCapacity = previousStarts == null
                        ? InitialCapacity
                        : checked(previousStarts.Length * 2);
                    var resizedStarts = ArrayPool<int>.Shared.Rent(requestedStartCapacity);
                    if (previousStarts != null)
                    {
                        previousStarts.AsSpan(0, _startCount).CopyTo(resizedStarts);
                        ArrayPool<int>.Shared.Return(previousStarts);
                    }

                    _starts = resizedStarts;
                }
            }
        }

        public bool TryPeek(out int start, out TValue value)
        {
            while (_startCount > 0)
            {
                var starts = _starts
                             ?? throw new InvalidOperationException(
                                 "Sparse pending starts are unavailable.");
                var candidate = starts[0];
                if (TryGetValue(candidate, out value))
                {
                    start = candidate;
                    return true;
                }

                DequeueStart();
            }

            start = 0;
            value = default;
            return false;

            bool TryGetValue(int candidateStart, out TValue candidateValue)
            {
                if (_entries == null)
                {
                    candidateValue = default;
                    return false;
                }

                var slot = FindSlot(candidateStart, out var found);
                if (!found)
                {
                    candidateValue = default;
                    return false;
                }

                candidateValue = _entries[slot].Value;
                return true;
            }
        }

        public void Remove(int start)
        {
            if (_entries == null)
                return;

            var slot = FindSlot(start, out var found);
            if (!found)
                return;

            _entries[slot].Generation = -_generation;
            Count--;
        }

        public void DiscardBefore(int start)
        {
            var candidatesBeforeCancellationCheck = CancellationPollingInterval;
            while (_startCount > 0)
            {
                if (--candidatesBeforeCancellationCheck == 0)
                {
                    _cancellationToken.ThrowIfCancellationRequested();
                    candidatesBeforeCancellationCheck = CancellationPollingInterval;
                }

                var starts = _starts
                             ?? throw new InvalidOperationException(
                                 "Sparse pending starts are unavailable.");
                var candidate = starts[0];
                if (candidate >= start)
                    return;

                DequeueStart();
                Remove(candidate);
            }
        }

        public void Dispose()
        {
            if (_entries is { } entries)
            {
                _entries = null;
                ArrayPool<SparseEntry>.Shared.Return(entries);
            }

            if (_starts is { } starts)
            {
                _starts = null;
                ArrayPool<int>.Shared.Return(starts);
            }

            Count = 0;
            _startCount = 0;
            _entryCapacity = 0;
            _resizeThreshold = 0;
            _usedEntryCount = 0;
            _terminalPatterns = null;
        }

        private int FindSlot(int start, out bool found)
        {
            var entries = _entries
                          ?? throw new InvalidOperationException(
                              "Sparse pending entries are unavailable.");
            var slot = unchecked(
                (int)((uint)start * 2_654_435_761U & (uint)(_entryCapacity - 1)));
            var firstRemovedSlot = -1;
            while (true)
            {
                var entry = entries[slot];
                if (entry.Generation == _generation)
                {
                    if (entry.Start == start)
                    {
                        found = true;
                        return slot;
                    }
                }
                else if (entry.Generation == -_generation)
                {
                    if (firstRemovedSlot < 0)
                        firstRemovedSlot = slot;
                }
                else
                {
                    found = false;
                    return firstRemovedSlot >= 0 ? firstRemovedSlot : slot;
                }

                slot++;
                if (slot == _entryCapacity)
                    slot = 0;
            }
        }

        private void DequeueStart()
        {
            var starts = _starts
                         ?? throw new InvalidOperationException(
                             "Sparse pending starts are unavailable.");
            var replacement = starts[--_startCount];
            if (_startCount == 0)
                return;

            var slot = 0;
            while (true)
            {
                var left = slot * 2 + 1;
                if (left >= _startCount)
                    break;

                var right = left + 1;
                var child = right < _startCount && starts[right] < starts[left]
                    ? right
                    : left;
                if (starts[child] >= replacement)
                    break;

                starts[slot] = starts[child];
                slot = child;
            }

            starts[slot] = replacement;
        }

        private struct SparseEntry(
            int start,
            TValue value,
            int generation)
        {
            public int Start = start;

            public TValue Value = value;

            public int Generation = generation;
        }
    }
}
