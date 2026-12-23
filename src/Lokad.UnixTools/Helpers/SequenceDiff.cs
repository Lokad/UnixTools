// Algorithmic strategy:
// - Remove the common prefix and suffix before comparing the unmatched middle.
// - For a bounded middle, compute a longest common subsequence using equality classes built from
//   hash groups, a rolling row sized to the shorter sequence, and a pooled two-bit traceback table.
// - Resolve ties deterministically in favor of deletions, then trace the table into edit operations.
// - Above the matrix limit, search for a sparse edit script with bounded Myers traceback.
//   On exhaustion replace the unmatched middle. Group the resulting operations into
//   context hunks with a final linear pass.

using System;
using System.Buffers;
using System.Collections.Generic;
using System.Threading;

namespace Lokad.UnixTools.Helpers;

/// <summary>Describes how one element participates in a sequence comparison.</summary>
public enum SequenceDiffKind
{
    /// <summary>The element is present in both sequences.</summary>
    Equal,

    /// <summary>The element is present only in the current sequence.</summary>
    Insert,

    /// <summary>The element is present only in the original sequence.</summary>
    Delete
}

/// <summary>One operation in an edit script derived from a longest common subsequence.</summary>
/// <typeparam name="T">The compared element type.</typeparam>
/// <param name="Kind">How the element participates in the comparison.</param>
/// <param name="Value">The original value for equal/deleted elements, or current value for insertions.</param>
/// <param name="OriginalIndex">The original index, or insertion point for an inserted element.</param>
/// <param name="CurrentIndex">The current index, or deletion point for a deleted element.</param>
public readonly record struct SequenceDiffOperation<T>(
    SequenceDiffKind Kind,
    T Value,
    int OriginalIndex,
    int CurrentIndex);

/// <summary>A contiguous range of diff operations to render as one hunk.</summary>
/// <param name="Start">The index of the first operation.</param>
/// <param name="Length">The number of operations in the hunk.</param>
/// <param name="OriginalStart">The one-based original start, or insertion point for an empty range.</param>
/// <param name="OriginalCount">The number of original elements represented by the hunk.</param>
/// <param name="CurrentStart">The one-based current start, or deletion point for an empty range.</param>
/// <param name="CurrentCount">The number of current elements represented by the hunk.</param>
public readonly record struct SequenceDiffHunk(
    int Start,
    int Length,
    int OriginalStart,
    int OriginalCount,
    int CurrentStart,
    int CurrentCount);

/// <summary>Builds deterministic edit operations between two finite sequences.</summary>
public static class SequenceDiff
{
    /// <summary>Estimates comparison and hunk workspace for text records, excluding their contents.</summary>
    public static long EstimateTextWorkspaceBytes(long recordCount)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(recordCount);
        // The matrix and sparse tracebacks each fit in 2 MiB and never coexist. Per record, include growing
        // input/context collections, operations, hunks, equality classes and pooled rows.
        const long FixedWorkspaceBytes = 2L * 1024 * 1024;
        const int RecordWorkspaceBytes = 384;
        return checked(FixedWorkspaceBytes + RecordWorkspaceBytes * recordCount);
    }

    // Row d holds the furthest original offset reached with d edits on diagonals -d, -d+2, ..., d.
    // Common ends have already been trimmed, so the zero-edit path starts at (0,0).
    private static bool TrySparseEdits<T>(IReadOnlyList<T> original, IReadOnlyList<T> current,
        IEqualityComparer<T> comparer, int start, int n, int m, List<SequenceDiffOperation<T>> output,
        CancellationToken token)
    {
        const int maxEdits = 1000;
        if (Math.Abs(n - m) > maxEdits)
            return false;

        static int Row(int d) => d * (d + 1) / 2;

        var trace = ArrayPool<int>.Shared.Rent(Row(maxEdits + 1));
        try
        {
            trace[0] = 0;
            long comparisons = (long)n + m + MaxCells;
            for (var d = 1; d <= maxEdits; d++)
            {
                token.ThrowIfCancellationRequested();
                for (var i = 0; i <= d; i++)
                {
                    var previous = Row(d - 1) + i;
                    var x = Insert(d, i) ? trace[previous] : trace[previous - 1] + 1;
                    var y = x - (2 * i - d);
                    while (x < n && y < m)
                    {
                        token.ThrowIfCancellationRequested();
                        if (--comparisons < 0)
                            return false;
                        if (!comparer.Equals(original[start + x], current[start + y]))
                            break;
                        x++;
                        y++;
                    }
                    trace[Row(d) + i] = x;
                    if (x != n || y != m)
                        continue;

                    var first = output.Count;
                    while (d > 0)
                    {
                        token.ThrowIfCancellationRequested();
                        var insert = Insert(d, i);
                        if (!insert) i--;
                        var end = trace[Row(--d) + i] + (insert ? 0 : 1);
                        while (x > end)
                        {
                            token.ThrowIfCancellationRequested();
                            x--;
                            y--;
                            output.Add(new(SequenceDiffKind.Equal, original[start + x], start + x, start + y));
                        }
                        if (insert)
                        {
                            y--;
                            output.Add(new(SequenceDiffKind.Insert, current[start + y], start + x, start + y));
                        }
                        else
                        {
                            x--;
                            output.Add(new(SequenceDiffKind.Delete, original[start + x], start + x, start + y));
                        }
                    }
                    output.Reverse(first, output.Count - first);
                    return true;
                }
            }
            return false;
        }
        finally { ArrayPool<int>.Shared.Return(trace); }

        bool Insert(int d, int i) =>
            i == 0 || i != d && trace[Row(d - 1) + i - 1] < trace[Row(d - 1) + i];
    }

    private const int MaxCells = 4_000_000;
    private const uint RepresentativeMarker = 1U << 31;
    private const uint OffsetMask = RepresentativeMarker - 1;

    /// <summary>
    /// Builds a deterministic insert/delete script based on the longest common subsequence.
    /// </summary>
    /// <remarks>
    /// Comparisons above the bounded backtrace size use a bounded sparse edit search. If the search
    /// exhausts its budget, only the unmatched middle is replaced.
    /// </remarks>
    public static IReadOnlyList<SequenceDiffOperation<T>> BuildOperations<T>(
        IReadOnlyList<T> original,
        IReadOnlyList<T> current,
        IEqualityComparer<T> comparer) =>
        BuildOperations(original, current, comparer, CancellationToken.None);

    /// <summary>
    /// Builds a deterministic insert/delete script based on the longest common subsequence.
    /// </summary>
    /// <remarks>
    /// Comparisons above the bounded backtrace size use a bounded sparse edit search. If the search
    /// exhausts its budget, only the unmatched middle is replaced.
    /// </remarks>
    public static IReadOnlyList<SequenceDiffOperation<T>> BuildOperations<T>(
        IReadOnlyList<T> original,
        IReadOnlyList<T> current,
        IEqualityComparer<T> comparer,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var originalCount = original.Count;
        var currentCount = current.Count;
        var commonPrefixCount = 0;
        while (commonPrefixCount < originalCount && commonPrefixCount < currentCount)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!comparer.Equals(original[commonPrefixCount], current[commonPrefixCount]))
                break;

            commonPrefixCount++;
        }

        var commonSuffixCount = 0;
        while (commonSuffixCount < originalCount - commonPrefixCount
               && commonSuffixCount < currentCount - commonPrefixCount)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!comparer.Equals(
                    original[originalCount - commonSuffixCount - 1],
                    current[currentCount - commonSuffixCount - 1]))
            {
                break;
            }

            commonSuffixCount++;
        }

        var originalMiddleEnd = originalCount - commonSuffixCount;
        var currentMiddleEnd = currentCount - commonSuffixCount;
        var originalMiddleCount = originalMiddleEnd - commonPrefixCount;
        var currentMiddleCount = currentMiddleEnd - commonPrefixCount;
        var maximumOperationCount = commonPrefixCount
                                    + originalMiddleCount
                                    + currentMiddleCount
                                    + commonSuffixCount;
        var operations = new List<SequenceDiffOperation<T>>(maximumOperationCount);

        for (var index = 0; index < commonPrefixCount; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            operations.Add(new SequenceDiffOperation<T>(
                SequenceDiffKind.Equal,
                original[index],
                index,
                index));
        }

        var matrixCellCount = ((long)originalMiddleCount + 1) * (currentMiddleCount + 1L);
        if (originalMiddleCount == 0
            || currentMiddleCount == 0
            || matrixCellCount > MaxCells)
        {
            if (originalMiddleCount == 0 || currentMiddleCount == 0 ||
                !TrySparseEdits(original, current, comparer, commonPrefixCount, originalMiddleCount, currentMiddleCount,
                    operations, cancellationToken))
            {
                for (var originalIndex = commonPrefixCount; originalIndex < originalMiddleEnd; originalIndex++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    operations.Add(new SequenceDiffOperation<T>(
                        SequenceDiffKind.Delete,
                        original[originalIndex],
                        originalIndex,
                        commonPrefixCount));
                }

                for (var currentIndex = commonPrefixCount; currentIndex < currentMiddleEnd; currentIndex++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    operations.Add(new SequenceDiffOperation<T>(
                        SequenceDiffKind.Insert,
                        current[currentIndex],
                        originalMiddleEnd,
                        currentIndex));
                }
            }
        }
        else
        {
            var directionCellCount = checked(originalMiddleCount * currentMiddleCount);
            var directionByteCount = checked((directionCellCount + 3) / 4);
            var rowLength = Math.Min(originalMiddleCount, currentMiddleCount) + 1;
            var directions = ArrayPool<byte>.Shared.Rent(directionByteCount);
            var nextRow = ArrayPool<ushort>.Shared.Rent(rowLength);
            var currentRow = ArrayPool<ushort>.Shared.Rent(rowLength);
            var originalClasses = ArrayPool<int>.Shared.Rent(originalMiddleCount);
            var currentClasses = ArrayPool<int>.Shared.Rent(currentMiddleCount);
            try
            {
                Array.Clear(directions, 0, directionByteCount);
                Array.Clear(nextRow, 0, rowLength);
                Array.Clear(currentRow, 0, rowLength);
                for (var originalOffset = 0; originalOffset < originalMiddleCount; originalOffset++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    originalClasses[originalOffset] = GetItemHashCode(
                        original[commonPrefixCount + originalOffset]);
                }

                for (var currentOffset = 0; currentOffset < currentMiddleCount; currentOffset++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    currentClasses[currentOffset] = GetItemHashCode(
                        current[commonPrefixCount + currentOffset]);
                }

                BuildEqualityClasses(originalClasses, currentClasses);

                if (currentMiddleCount <= originalMiddleCount)
                {
                    for (var originalOffset = originalMiddleCount - 1; originalOffset >= 0; originalOffset--)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        currentRow[currentMiddleCount] = 0;
                        for (var currentOffset = currentMiddleCount - 1; currentOffset >= 0; currentOffset--)
                        {
                            var direction = SequenceEditDirection.Equal;
                            if (originalClasses[originalOffset] >= 0
                                && originalClasses[originalOffset] == currentClasses[currentOffset])
                            {
                                currentRow[currentOffset] = checked((ushort)(nextRow[currentOffset + 1] + 1));
                            }
                            else if (nextRow[currentOffset] >= currentRow[currentOffset + 1])
                            {
                                direction = SequenceEditDirection.Delete;
                                currentRow[currentOffset] = nextRow[currentOffset];
                            }
                            else
                            {
                                direction = SequenceEditDirection.Insert;
                                currentRow[currentOffset] = currentRow[currentOffset + 1];
                            }

                            SetDirection(originalOffset, currentOffset, direction);
                        }

                        (nextRow, currentRow) = (currentRow, nextRow);
                    }
                }
                else
                {
                    for (var currentOffset = currentMiddleCount - 1; currentOffset >= 0; currentOffset--)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        currentRow[originalMiddleCount] = 0;
                        for (var originalOffset = originalMiddleCount - 1; originalOffset >= 0; originalOffset--)
                        {
                            var direction = SequenceEditDirection.Equal;
                            if (originalClasses[originalOffset] >= 0
                                && originalClasses[originalOffset] == currentClasses[currentOffset])
                            {
                                currentRow[originalOffset] = checked((ushort)(nextRow[originalOffset + 1] + 1));
                            }
                            else if (currentRow[originalOffset + 1] >= nextRow[originalOffset])
                            {
                                direction = SequenceEditDirection.Delete;
                                currentRow[originalOffset] = currentRow[originalOffset + 1];
                            }
                            else
                            {
                                direction = SequenceEditDirection.Insert;
                                currentRow[originalOffset] = nextRow[originalOffset];
                            }

                            SetDirection(originalOffset, currentOffset, direction);
                        }

                        (nextRow, currentRow) = (currentRow, nextRow);
                    }
                }

                var traceOriginalOffset = 0;
                var traceCurrentOffset = 0;
                while (traceOriginalOffset < originalMiddleCount && traceCurrentOffset < currentMiddleCount)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var originalIndex = commonPrefixCount + traceOriginalOffset;
                    var currentIndex = commonPrefixCount + traceCurrentOffset;
                    switch (GetDirection(traceOriginalOffset, traceCurrentOffset))
                    {
                        case SequenceEditDirection.Equal:
                            operations.Add(new SequenceDiffOperation<T>(
                                SequenceDiffKind.Equal,
                                original[originalIndex],
                                originalIndex,
                                currentIndex));
                            traceOriginalOffset++;
                            traceCurrentOffset++;
                            break;
                        case SequenceEditDirection.Delete:
                            operations.Add(new SequenceDiffOperation<T>(
                                SequenceDiffKind.Delete,
                                original[originalIndex],
                                originalIndex,
                                currentIndex));
                            traceOriginalOffset++;
                            break;
                        case SequenceEditDirection.Insert:
                            operations.Add(new SequenceDiffOperation<T>(
                                SequenceDiffKind.Insert,
                                current[currentIndex],
                                originalIndex,
                                currentIndex));
                            traceCurrentOffset++;
                            break;
                        default:
                            throw new InvalidOperationException("Unsupported sequence edit direction.");
                    }
                }

                while (traceOriginalOffset < originalMiddleCount)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var originalIndex = commonPrefixCount + traceOriginalOffset;
                    operations.Add(new SequenceDiffOperation<T>(
                        SequenceDiffKind.Delete,
                        original[originalIndex],
                        originalIndex,
                        commonPrefixCount + traceCurrentOffset));
                    traceOriginalOffset++;
                }

                while (traceCurrentOffset < currentMiddleCount)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var currentIndex = commonPrefixCount + traceCurrentOffset;
                    operations.Add(new SequenceDiffOperation<T>(
                        SequenceDiffKind.Insert,
                        current[currentIndex],
                        commonPrefixCount + traceOriginalOffset,
                        currentIndex));
                    traceCurrentOffset++;
                }
            }
            finally
            {
                ArrayPool<int>.Shared.Return(currentClasses);
                ArrayPool<int>.Shared.Return(originalClasses);
                ArrayPool<ushort>.Shared.Return(currentRow);
                ArrayPool<ushort>.Shared.Return(nextRow);
                ArrayPool<byte>.Shared.Return(directions);
            }

            void SetDirection(
                int originalOffset,
                int currentOffset,
                SequenceEditDirection direction)
            {
                var cellIndex = originalOffset * currentMiddleCount + currentOffset;
                var shift = (cellIndex & 3) * 2;
                directions[cellIndex >> 2] |= checked((byte)((byte)direction << shift));
            }

            SequenceEditDirection GetDirection(int originalOffset, int currentOffset)
            {
                var cellIndex = originalOffset * currentMiddleCount + currentOffset;
                var shift = (cellIndex & 3) * 2;
                return (SequenceEditDirection)((directions[cellIndex >> 2] >> shift) & 3);
            }
        }

        for (var offset = 0; offset < commonSuffixCount; offset++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var originalIndex = originalMiddleEnd + offset;
            var currentIndex = currentMiddleEnd + offset;
            operations.Add(new SequenceDiffOperation<T>(
                SequenceDiffKind.Equal,
                original[originalIndex],
                originalIndex,
                currentIndex));
        }

        return operations;

        void BuildEqualityClasses(int[] originalClasses, int[] currentClasses)
        {
            var originalIsSmaller = originalMiddleCount <= currentMiddleCount;
            var smaller = originalIsSmaller ? original : current;
            var larger = originalIsSmaller ? current : original;
            var smallerCount = originalIsSmaller ? originalMiddleCount : currentMiddleCount;
            var largerCount = originalIsSmaller ? currentMiddleCount : originalMiddleCount;
            var smallerClasses = originalIsSmaller ? originalClasses : currentClasses;
            var largerClasses = originalIsSmaller ? currentClasses : originalClasses;
            var smallerPairs = ArrayPool<long>.Shared.Rent(smallerCount);
            var sharedHashGroups = ArrayPool<byte>.Shared.Rent(smallerCount);
            try
            {
                Array.Clear(sharedHashGroups, 0, smallerCount);
                for (var offset = 0; offset < smallerCount; offset++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    smallerPairs[offset] = ((long)smallerClasses[offset] << 32) | (uint)offset;
                }

                // The matrix bound caps the smaller side below 2,000 elements, keeping this sort bounded.
                Array.Sort(smallerPairs, 0, smallerCount);
                for (var offset = 0; offset < largerCount; offset++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var groupStart = FindHashGroupStart(largerClasses[offset]);
                    if (groupStart >= 0)
                        sharedHashGroups[groupStart] = 1;
                }

                smallerClasses.AsSpan(0, smallerCount).Fill(-1);
                var nextEqualityClass = 0;
                var hashGroupStart = 0;
                while (hashGroupStart < smallerCount)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var hash = (int)(smallerPairs[hashGroupStart] >> 32);
                    var hashGroupEnd = hashGroupStart + 1;
                    while (hashGroupEnd < smallerCount
                           && (int)(smallerPairs[hashGroupEnd] >> 32) == hash)
                    {
                        hashGroupEnd++;
                    }

                    if (sharedHashGroups[hashGroupStart] != 0)
                    {
                        for (var position = hashGroupStart; position < hashGroupEnd; position++)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var offset = GetPairOffset(smallerPairs[position]);
                            var equalityClass = -1;
                            for (var representative = hashGroupStart;
                                 representative < position;
                                 representative++)
                            {
                                var encodedOffset = (uint)smallerPairs[representative];
                                if ((encodedOffset & RepresentativeMarker) == 0)
                                    continue;

                                var representativeOffset = (int)(encodedOffset & OffsetMask);
                                if (!comparer.Equals(
                                        smaller[commonPrefixCount + representativeOffset],
                                        smaller[commonPrefixCount + offset]))
                                {
                                    continue;
                                }

                                equalityClass = smallerClasses[representativeOffset];
                                break;
                            }

                            if (equalityClass < 0)
                            {
                                equalityClass = nextEqualityClass++;
                                smallerPairs[position] |= RepresentativeMarker;
                            }

                            smallerClasses[offset] = equalityClass;
                        }
                    }

                    hashGroupStart = hashGroupEnd;
                }

                for (var offset = 0; offset < largerCount; offset++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var hash = largerClasses[offset];
                    var groupStart = FindHashGroupStart(hash);
                    var equalityClass = -1;
                    if (groupStart >= 0 && sharedHashGroups[groupStart] != 0)
                    {
                        for (var position = groupStart;
                             position < smallerCount && (int)(smallerPairs[position] >> 32) == hash;
                             position++)
                        {
                            var encodedOffset = (uint)smallerPairs[position];
                            if ((encodedOffset & RepresentativeMarker) == 0)
                                continue;

                            var representativeOffset = (int)(encodedOffset & OffsetMask);
                            if (!comparer.Equals(
                                    smaller[commonPrefixCount + representativeOffset],
                                    larger[commonPrefixCount + offset]))
                            {
                                continue;
                            }

                            equalityClass = smallerClasses[representativeOffset];
                            break;
                        }
                    }

                    largerClasses[offset] = equalityClass;
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(sharedHashGroups);
                ArrayPool<long>.Shared.Return(smallerPairs);
            }

            int FindHashGroupStart(int hash)
            {
                var lower = 0;
                var upper = smallerCount;
                while (lower < upper)
                {
                    var middle = lower + ((upper - lower) >> 1);
                    if ((int)(smallerPairs[middle] >> 32) < hash)
                        lower = middle + 1;
                    else
                        upper = middle;
                }

                return lower < smallerCount && (int)(smallerPairs[lower] >> 32) == hash
                    ? lower
                    : -1;
            }

            static int GetPairOffset(long pair) => (int)((uint)pair & OffsetMask);
        }

        int GetItemHashCode(T item) => item is null ? 0 : comparer.GetHashCode(item);
    }

    /// <summary>Groups edit operations into non-overlapping hunks with surrounding context.</summary>
    public static IReadOnlyList<SequenceDiffHunk> BuildHunks<T>(
        IReadOnlyList<SequenceDiffOperation<T>> operations,
        int contextCount) =>
        BuildHunks(operations, contextCount, CancellationToken.None);

    /// <summary>Groups edit operations into non-overlapping hunks with surrounding context.</summary>
    public static IReadOnlyList<SequenceDiffHunk> BuildHunks<T>(
        IReadOnlyList<SequenceDiffOperation<T>> operations,
        int contextCount,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(contextCount);
        cancellationToken.ThrowIfCancellationRequested();

        var hunks = new List<SequenceDiffHunk>();
        var operationIndex = 0;
        var activeStart = -1;
        var activeEnd = -1;
        while (operationIndex < operations.Count)
        {
            while (operationIndex < operations.Count)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (operations[operationIndex].Kind != SequenceDiffKind.Equal)
                    break;

                operationIndex++;
            }

            if (operationIndex >= operations.Count)
            {
                break;
            }

            var changeStart = operationIndex;
            while (operationIndex < operations.Count)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (operations[operationIndex].Kind == SequenceDiffKind.Equal)
                    break;

                operationIndex++;
            }

            var candidateStart = (int)Math.Max(0L, (long)changeStart - contextCount);
            var candidateEnd = (int)Math.Min(
                operations.Count,
                (long)operationIndex + contextCount);
            if (activeStart < 0)
            {
                activeStart = candidateStart;
                activeEnd = candidateEnd;
            }
            else if (candidateStart <= activeEnd)
            {
                activeEnd = Math.Max(activeEnd, candidateEnd);
            }
            else
            {
                hunks.Add(CreateHunk(activeStart, activeEnd));
                activeStart = candidateStart;
                activeEnd = candidateEnd;
            }
        }

        if (activeStart >= 0)
        {
            hunks.Add(CreateHunk(activeStart, activeEnd));
        }

        return hunks;

        SequenceDiffHunk CreateHunk(int start, int end)
        {
            var originalCount = 0;
            var currentCount = 0;
            var originalStart = -1;
            var currentStart = -1;
            for (var index = start; index < end; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var operation = operations[index];
                if (operation.Kind is SequenceDiffKind.Equal or SequenceDiffKind.Delete)
                {
                    originalStart = originalStart < 0 ? operation.OriginalIndex + 1 : originalStart;
                    originalCount++;
                }

                if (operation.Kind is SequenceDiffKind.Equal or SequenceDiffKind.Insert)
                {
                    currentStart = currentStart < 0 ? operation.CurrentIndex + 1 : currentStart;
                    currentCount++;
                }
            }

            var first = operations[start];
            return new SequenceDiffHunk(
                start,
                end - start,
                originalStart < 0 ? first.OriginalIndex : originalStart,
                originalCount,
                currentStart < 0 ? first.CurrentIndex : currentStart,
                currentCount);
        }
    }

    private enum SequenceEditDirection : byte
    {
        Equal,
        Delete,
        Insert
    }
}
