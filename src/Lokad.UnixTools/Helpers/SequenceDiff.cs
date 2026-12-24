// Trim equal ends and classify the remaining values once. In the bounded
// middle use bidirectional Myers search and align change runs on equal lines.
// Above the work limit use bounded sparse traceback, then replace only the
// unmatched middle if that search exhausts its budget.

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
        // Sparse traceback fits in 2 MiB. Per record, include growing
        // input/context collections, operations, hunks, equality classes and linear frontiers.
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
    /// Comparisons above the bounded search size use a bounded sparse edit search. If the search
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
    /// Comparisons above the bounded search size use a bounded sparse edit search. If the search
    /// exhausts its budget, only the unmatched middle is replaced.
    /// </remarks>
    public static IReadOnlyList<SequenceDiffOperation<T>> BuildOperations<T>(
        IReadOnlyList<T> original,
        IReadOnlyList<T> current,
        IEqualityComparer<T> comparer,
        CancellationToken cancellationToken) =>
        BuildOperations(original, current, comparer, comparer, null, null, minimal: false, speedLargeFiles: false, cancellationToken);

    internal static IReadOnlyList<SequenceDiffOperation<T>> BuildOperations<T>(
        IReadOnlyList<T> original, IReadOnlyList<T> current, IEqualityComparer<T> comparer,
        IEqualityComparer<T> boundaryComparer, IReadOnlySet<T>? prefixValues, Predicate<T>? ignore,
        bool minimal, bool speedLargeFiles, CancellationToken cancellationToken)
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
            if (!boundaryComparer.Equals(
                    original[originalCount - commonSuffixCount - 1],
                    current[currentCount - commonSuffixCount - 1]))
            {
                break;
            }

            commonSuffixCount++;
        }

        // Preserve the bounded sparse fallback for large files that differ
        // only in spelling across a long suffix.
        if (!ReferenceEquals(boundaryComparer, comparer) &&
            (originalCount - commonPrefixCount - commonSuffixCount + 1L) *
            (currentCount - commonPrefixCount - commonSuffixCount + 1L) > MaxCells)
        {
            while (commonSuffixCount < originalCount - commonPrefixCount
                   && commonSuffixCount < currentCount - commonPrefixCount
                   && comparer.Equals(original[originalCount - commonSuffixCount - 1],
                       current[currentCount - commonSuffixCount - 1]))
            {
                cancellationToken.ThrowIfCancellationRequested();
                commonSuffixCount++;
            }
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

        var cells = ((long)originalMiddleCount + 1) * (currentMiddleCount + 1L);
        var large = cells > MaxCells;
        var preferSparse = speedLargeFiles && !minimal && cells > MaxCells / 2;
        var sparse = originalMiddleCount != 0 && currentMiddleCount != 0 && (large || preferSparse)
            && TrySparseEdits(original, current, comparer, commonPrefixCount, originalMiddleCount, currentMiddleCount,
                operations, cancellationToken);
        if (!sparse && (originalMiddleCount == 0 || currentMiddleCount == 0 || large))
        {
            var left = commonPrefixCount;
            var right = commonPrefixCount;
            if (ignore != null)
            {
                // A wholesale replacement would make unchanged, significant lines
                // count as changes. Anchor on equal rows in one forward pass.
                // Keep intervening ignored rows in the edit script so the caller
                // can still report them as part of a mixed change.
                var x = left;
                var y = right;
                while (x < originalMiddleEnd && y < currentMiddleEnd)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (comparer.Equals(original[x], current[y]))
                    {
                        ReplaceUntil(x, y);
                        operations.Add(new(SequenceDiffKind.Equal, original[x], x, y));
                        left = ++x;
                        right = ++y;
                        continue;
                    }
                    var startX = x;
                    var startY = y;
                    // Scan a run once, without reapplying a pattern to the
                    // same opposing line for each ignored record.
                    while (x < originalMiddleEnd && ignore(original[x]))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        x++;
                    }
                    while (y < currentMiddleEnd && ignore(current[y]))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        y++;
                    }
                    if (x == startX && y == startY)
                    {
                        x++;
                        y++;
                    }
                }
            }
            ReplaceUntil(originalMiddleEnd, currentMiddleEnd);

            void ReplaceUntil(int x, int y)
            {
                for (; left < x; left++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    operations.Add(new(SequenceDiffKind.Delete, original[left], left, right));
                }
                for (; right < y; right++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    operations.Add(new(SequenceDiffKind.Insert, current[right], left, right));
                }
            }
        }
        else if (!sparse)
        {
            var originalClasses = ArrayPool<int>.Shared.Rent(originalMiddleCount);
            var currentClasses = ArrayPool<int>.Shared.Rent(currentMiddleCount);
            try
            {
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

                var deleted = new bool[originalMiddleCount];
                var inserted = new bool[currentMiddleCount];
                if (!minimal && prefixValues != null)
                {
                    IncludePrefixValues(originalClasses, original, originalMiddleCount);
                    IncludePrefixValues(currentClasses, current, currentMiddleCount);
                }
                Match(originalClasses, currentClasses, deleted, inserted, minimal, cancellationToken);
                Align(originalClasses, deleted, inserted, cancellationToken);
                Align(currentClasses, inserted, deleted, cancellationToken);

                var x = 0;
                var y = 0;
                while (x < deleted.Length || y < inserted.Length)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var left = commonPrefixCount + x;
                    var right = commonPrefixCount + y;
                    if (x < deleted.Length && deleted[x])
                    {
                        operations.Add(new(SequenceDiffKind.Delete, original[left], left, right));
                        x++;
                    }
                    else if (y < inserted.Length && inserted[y])
                    {
                        operations.Add(new(SequenceDiffKind.Insert, current[right], left, right));
                        y++;
                    }
                    else
                    {
                        operations.Add(new(SequenceDiffKind.Equal, original[left], left, right));
                        x++;
                        y++;
                    }
                }
            }
            finally
            {
                ArrayPool<int>.Shared.Return(currentClasses);
                ArrayPool<int>.Shared.Return(originalClasses);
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

        void IncludePrefixValues(int[] classes, IReadOnlyList<T> input, int count)
        {
            for (var i = 0; i < count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (classes[i] < 0 && prefixValues?.Contains(input[commonPrefixCount + i]) == true)
                    classes[i] = -2; // Keep as a candidate, but never match in the remaining input.
            }
        }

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

    // Keep an index map so that skipping lines absent from the other file
    // can't change line numbers. Minimal mode retains all candidates.
    private static void Match(int[] a, int[] b, bool[] deleted, bool[] inserted, bool minimal, CancellationToken token)
    {
        var left = Candidates(a, deleted);
        var right = Candidates(b, inserted);
        if (left.Count == 0 || right.Count == 0)
            return;
        var origin = right.Count + 1;
        var size = left.Count + right.Count + 3;
        var forward = ArrayPool<int>.Shared.Rent(size);
        var backward = ArrayPool<int>.Shared.Rent(size);
        try
        {
            Visit(0, left.Count, 0, right.Count);
        }
        finally
        {
            ArrayPool<int>.Shared.Return(backward);
            ArrayPool<int>.Shared.Return(forward);
        }

        ArraySegment<int> Candidates(int[] classes, bool[] changes)
        {
            var indices = new int[changes.Length];
            var count = 0;
            for (var i = 0; i < changes.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                changes[i] = true;
                if (minimal || classes[i] != -1)
                    indices[count++] = i;
            }
            return new(indices, 0, count);
        }

        bool Equal(int x, int y) => a[left[x]] >= 0 && a[left[x]] == b[right[y]];

        void Visit(int x0, int x1, int y0, int y1)
        {
            token.ThrowIfCancellationRequested();
            while (x0 < x1 && y0 < y1 && Equal(x0, y0))
                deleted[left[x0++]] = inserted[right[y0++]] = false;
            while (x0 < x1 && y0 < y1 && Equal(x1 - 1, y1 - 1))
                deleted[left[--x1]] = inserted[right[--y1]] = false;
            if (x0 == x1 || y0 == y1)
                return;
            var (x, y) = Bisect(x0, x1, y0, y1);
            Visit(x0, x, y0, y);
            Visit(x, x1, y, y1);
        }

        // A diagonal stores x, with y = x - (diagonal - origin). Expand
        // both ends in descending diagonal order to resolve equal-cost ties.
        (int X, int Y) Bisect(int x0, int x1, int y0, int y1)
        {
            var low = origin + x0 - y1;
            var high = origin + x1 - y0;
            var fMin = origin + x0 - y0;
            var bMin = origin + x1 - y1;
            var fMax = fMin;
            var bMax = bMin;
            var odd = ((fMin - bMin) & 1) != 0;
            forward[fMin] = x0;
            backward[bMin] = x1;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (fMin > low) forward[--fMin - 1] = -1;
                else fMin++;
                if (fMax < high) forward[++fMax + 1] = -1;
                else fMax--;
                for (var d = fMax; d >= fMin; d -= 2)
                {
                    var x = Math.Max(forward[d - 1] + 1, forward[d + 1]);
                    var y = x - d + origin;
                    while (x < x1 && y < y1 && Equal(x, y))
                    {
                        x++;
                        y++;
                    }
                    forward[d] = x;
                    if (odd && d >= bMin && d <= bMax && x >= backward[d])
                        return (x, y);
                }

                if (bMin > low) backward[--bMin - 1] = int.MaxValue;
                else bMin++;
                if (bMax < high) backward[++bMax + 1] = int.MaxValue;
                else bMax--;
                for (var d = bMax; d >= bMin; d -= 2)
                {
                    var x = Math.Min(backward[d - 1], backward[d + 1] - 1);
                    var y = x - d + origin;
                    while (x > x0 && y > y0 && Equal(x - 1, y - 1))
                    {
                        x--;
                        y--;
                    }
                    backward[d] = x;
                    if (!odd && d >= fMin && d <= fMax && x <= forward[d])
                        return (x, y);
                }
            }
        }
    }

    // Slide an edit across equal records, merging adjacent edits where
    // possible. Prefer the last position aligned with a change on the other side.
    private static void Align(int[] values, bool[] changed, bool[] other, CancellationToken token)
    {
        var i = 0;
        var j = 0;
        while (i < changed.Length)
        {
            token.ThrowIfCancellationRequested();
            while (j < other.Length && other[j])
                j++;
            if (!changed[i])
            {
                i++;
                j++;
                continue;
            }

            var start = i;
            while (i < changed.Length && changed[i])
                i++;
            int length;
            int aligned;
            do
            {
                token.ThrowIfCancellationRequested();
                length = i - start;
                while (start > 0 && values[start - 1] == values[i - 1])
                {
                    SlideBack();
                    while (start > 0 && changed[start - 1])
                        start--;
                }
                aligned = j > 0 && other[j - 1] ? i : changed.Length;
                while (i < changed.Length && values[start] == values[i])
                {
                    changed[start++] = false;
                    changed[i++] = true;
                    while (i < changed.Length && changed[i])
                        i++;
                    j++;
                    while (j < other.Length && other[j])
                    {
                        aligned = i;
                        j++;
                    }
                }
            } while (length != i - start);
            while (aligned < i)
                SlideBack();

            void SlideBack()
            {
                changed[--start] = true;
                changed[--i] = false;
                do j--; while (other[j]);
            }
        }
    }
}
