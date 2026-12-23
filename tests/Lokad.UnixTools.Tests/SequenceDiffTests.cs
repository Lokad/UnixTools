using Lokad.UnixTools.Helpers;

namespace Lokad.UnixTools.Tests;

public sealed class SequenceDiffTests
{
    [Fact]
    public void BuildOperations_ReconstructsShortestEditsWithEitherRollingSequence()
    {
        var random = new Random(18288);
        for (var iteration = 0; iteration < 200; iteration++)
        {
            var original = BuildSequence(random, random.Next(2, 18));
            var current = BuildSequence(random, random.Next(2, 18));

            var operations = SequenceDiff.BuildOperations(original, current, StringComparer.Ordinal);

            AssertValidShortestEdit(original, current, operations);
        }

        static string[] BuildSequence(Random random, int length)
        {
            var sequence = new string[length];
            for (var index = 0; index < length; index++)
                sequence[index] = ((char)('a' + random.Next(5))).ToString();
            return sequence;
        }

        static void AssertValidShortestEdit(
            IReadOnlyList<string> original,
            IReadOnlyList<string> current,
            IReadOnlyList<SequenceDiffOperation<string>> operations)
        {
            var originalIndex = 0;
            var currentIndex = 0;
            var editCount = 0;
            foreach (var operation in operations)
            {
                Assert.Equal(originalIndex, operation.OriginalIndex);
                Assert.Equal(currentIndex, operation.CurrentIndex);
                switch (operation.Kind)
                {
                    case SequenceDiffKind.Equal:
                        Assert.Equal(original[originalIndex], operation.Value);
                        Assert.Equal(current[currentIndex], operation.Value);
                        originalIndex++;
                        currentIndex++;
                        break;
                    case SequenceDiffKind.Delete:
                        Assert.Equal(original[originalIndex], operation.Value);
                        originalIndex++;
                        editCount++;
                        break;
                    case SequenceDiffKind.Insert:
                        Assert.Equal(current[currentIndex], operation.Value);
                        currentIndex++;
                        editCount++;
                        break;
                    default:
                        throw new InvalidOperationException("Unsupported sequence diff kind.");
                }
            }

            Assert.Equal(original.Count, originalIndex);
            Assert.Equal(current.Count, currentIndex);
            Assert.Equal(
                original.Count + current.Count - 2 * LongestCommonSubsequenceLength(original, current),
                editCount);
        }

        static int LongestCommonSubsequenceLength(
            IReadOnlyList<string> original,
            IReadOnlyList<string> current)
        {
            var next = new int[current.Count + 1];
            var row = new int[current.Count + 1];
            for (var originalIndex = original.Count - 1; originalIndex >= 0; originalIndex--)
            {
                for (var currentIndex = current.Count - 1; currentIndex >= 0; currentIndex--)
                {
                    row[currentIndex] = original[originalIndex] == current[currentIndex]
                        ? next[currentIndex + 1] + 1
                        : Math.Max(next[currentIndex], row[currentIndex + 1]);
                }

                (next, row) = (row, next);
            }

            return next[0];
        }
    }

    [Theory]
    [InlineData(1900)]
    [InlineData(2100)]
    [InlineData(30000)]
    public void SparseChangesRetainUnchangedRunsAndShiftedIndexes(int length)
    {
        var before = Enumerable.Range(0, length).ToArray();
        var after = before.Take(2).Concat([-1, -2]).Concat(before.Skip(2).Take(length - 6))
            .Concat(before.TakeLast(3)).ToArray();
        var edits = SequenceDiff.BuildOperations(before, after, EqualityComparer<int>.Default);
        Assert.Equal(3, edits.Count(e => e.Kind != SequenceDiffKind.Equal));
        Assert.Equal(before, edits.Where(e => e.Kind != SequenceDiffKind.Insert).Select(e => e.Value));
        Assert.Equal(after, edits.Where(e => e.Kind != SequenceDiffKind.Delete).Select(e => e.Value));
        Assert.Contains(new SequenceDiffOperation<int>(SequenceDiffKind.Delete, length - 4, length - 4, length - 2), edits);
    }

    [Fact]
    public void BuildOperations_ReplacesOnlyTheUnmatchedMiddleAboveTheMatrixLimit()
    {
        var original = Enumerable.Range(0, 2_000).Select(static index => $"old-{index}").ToArray();
        var current = Enumerable.Range(0, 2_000).Select(static index => $"new-{index}").ToArray();

        var operations = SequenceDiff.BuildOperations(original, current, StringComparer.Ordinal);

        Assert.Equal(4_000, operations.Count);
        for (var index = 0; index < original.Length; index++)
        {
            Assert.Equal(
                new SequenceDiffOperation<string>(SequenceDiffKind.Delete, original[index], index, 0),
                operations[index]);
        }

        for (var index = 0; index < current.Length; index++)
        {
            Assert.Equal(
                new SequenceDiffOperation<string>(
                    SequenceDiffKind.Insert,
                    current[index],
                    original.Length,
                    index),
                operations[original.Length + index]);
        }
    }

    [Fact]
    public void BuildOperations_UsesHashesBeforeComparingMatrixElements()
    {
        var original = Enumerable.Range(0, 1_000).Select(static index => $"a-{index}").ToArray();
        var current = Enumerable.Range(0, 1_000).Select(static index => $"b-{index}").ToArray();
        var comparer = new PrefixHashCountingComparer();

        var operations = SequenceDiff.BuildOperations(original, current, comparer);

        Assert.Equal(2_000, operations.Count);
        Assert.Equal(2, comparer.EqualityCount);
        Assert.Equal(2_000, comparer.HashCount);
    }

    [Fact]
    public void BuildOperations_CanonicalizesRepeatedElementsBeforeBuildingMatrix()
    {
        const int sequenceLength = 1_999;
        var original = Enumerable.Range(0, sequenceLength)
            .Select(static index => index % 2 == 0 ? "a" : "b")
            .ToArray();
        var current = Enumerable.Range(0, sequenceLength)
            .Select(static index => index % 2 == 0 ? "b" : "a")
            .ToArray();
        var comparer = new ConstantHashCountingComparer();

        var operations = SequenceDiff.BuildOperations(original, current, comparer);

        Assert.Equal(sequenceLength + 1, operations.Count);
        Assert.Equal(2, operations.Count(static operation => operation.Kind != SequenceDiffKind.Equal));
        Assert.True(comparer.EqualityCount < 10_000);
    }

    [Fact]
    public void BuildOperations_ObservesCancellationWhileBuildingTheMatrix()
    {
        var original = Enumerable.Range(0, 10).Select(static index => $"a-{index}").ToArray();
        var current = Enumerable.Range(0, 10).Select(static index => $"b-{index}").ToArray();
        using var cancellation = new CancellationTokenSource();
        var comparer = new MatrixCancelingComparer(cancellation);

        Assert.Throws<OperationCanceledException>(() =>
            SequenceDiff.BuildOperations(original, current, comparer, cancellation.Token));
    }

    [Fact]
    public void BuildOperations_ObservesCancellationWhileCopyingTheCommonPrefix()
    {
        var sequence = Enumerable.Range(0, 100).Select(static index => $"value-{index}").ToArray();
        using var cancellation = new CancellationTokenSource();
        var comparer = new PrefixCancelingComparer(cancellation, sequence.Length);

        Assert.Throws<OperationCanceledException>(() =>
            SequenceDiff.BuildOperations(sequence, sequence, comparer, cancellation.Token));
    }

    [Fact]
    public void BuildHunks_ObservesCancellation()
    {
        var operations = Enumerable.Range(0, 100)
            .Select(static index => new SequenceDiffOperation<int>(
                SequenceDiffKind.Equal,
                index,
                index,
                index))
            .ToArray();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            SequenceDiff.BuildHunks(operations, 3, cancellation.Token));
    }

    [Fact]
    public void BuildHunks_SaturatesLargeContextAtSequenceBounds()
    {
        var operations = new[]
        {
            new SequenceDiffOperation<int>(SequenceDiffKind.Insert, 42, 0, 0)
        };

        var hunks = SequenceDiff.BuildHunks(operations, int.MaxValue);

        Assert.Equal(
            new SequenceDiffHunk(0, 1, 0, 0, 1, 1),
            Assert.Single(hunks));
    }

    private sealed class PrefixHashCountingComparer : IEqualityComparer<string>
    {
        public int EqualityCount { get; private set; }

        public int HashCount { get; private set; }

        public bool Equals(string? left, string? right)
        {
            EqualityCount++;
            return string.Equals(left, right, StringComparison.Ordinal);
        }

        public int GetHashCode(string value)
        {
            HashCount++;
            return value[0];
        }
    }

    private sealed class MatrixCancelingComparer(CancellationTokenSource cancellation) : IEqualityComparer<string>
    {
        private int _equalityCount;

        public bool Equals(string? left, string? right)
        {
            _equalityCount++;
            if (_equalityCount == 3)
                cancellation.Cancel();

            return string.Equals(left, right, StringComparison.Ordinal);
        }

        public int GetHashCode(string value) => 0;
    }

    private sealed class ConstantHashCountingComparer : IEqualityComparer<string>
    {
        public int EqualityCount { get; private set; }

        public bool Equals(string? left, string? right)
        {
            EqualityCount++;
            return string.Equals(left, right, StringComparison.Ordinal);
        }

        public int GetHashCode(string value) => 0;
    }

    private sealed class PrefixCancelingComparer(
        CancellationTokenSource cancellation,
        int cancelAfter) : IEqualityComparer<string>
    {
        private int _equalityCount;

        public bool Equals(string? left, string? right)
        {
            _equalityCount++;
            if (_equalityCount == cancelAfter)
                cancellation.Cancel();

            return string.Equals(left, right, StringComparison.Ordinal);
        }

        public int GetHashCode(string value) => StringComparer.Ordinal.GetHashCode(value);
    }
}
