using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting.Tools;

namespace Lokad.UnixTools.Tools;

internal enum DiffInputMode
{
    DetectBinary,
    ForceText,
    CompareBytes
}

internal enum ComparisonMessage
{
    Identical,
    Different,
    BinaryDifference
}

/// <summary>Identifies the relation between two byte streams, or an incomplete comparison.</summary>
internal enum ByteComparisonKind
{
    Incomplete,
    Equal,
    Different,
    LeftEndOfFile,
    RightEndOfFile
}

/// <summary>
/// Describes a byte comparison independently of read errors and output closure or failure.
/// Positions are used for first-difference and EOF diagnostics; line numbers are tracked
/// only in first-difference mode. A read error makes the comparison incomplete.
/// </summary>
internal readonly record struct ByteComparisonResult(
    ByteComparisonKind Kind,
    long ByteOffset,
    long LineNumber,
    TextInputFailure? ReadError,
    DescriptorWriteResult Output)
{
    internal (byte Left, byte Right)? FirstDifference { get; init; }
    internal bool EndsWithNewline { get; init; }
}

internal readonly record struct ByteComparisonRange(long SkipLeft, long SkipRight, long Limit)
{
    public static ByteComparisonRange Entire => new(0, 0, long.MaxValue);
}

internal static partial class TextToolIO
{
    private const int ByteComparisonBufferSize = 64 * 1024;

    private enum ByteComparisonMode
    {
        EqualityOnly,
        FirstDifferencePosition,
        AllDifferences
    }

    public static ValueTask<ByteComparisonResult> CompareBytesAsync(
        TextInput left, TextInput right, IMemoryBudget memoryBudget, ByteComparisonRange range) =>
        CompareBytesCoreAsync(left, right, memoryBudget, range, ByteComparisonMode.FirstDifferencePosition, reportDifferences: null);

    /// <summary>Returns null when the caller must compare records. Diagnoses a byte read error once.</summary>
    public static async ValueTask<ByteComparisonKind?> TryCompareAsBytesAsync(
        IShellHost host, IReadOnlyList<TextInput> inputs, DiffInputMode mode, FileDescriptor standardError,
        string command, CancellationToken cancellationToken)
    {
        var left = inputs[0];
        var right = inputs[1];
        if (mode == DiffInputMode.ForceText || mode == DiffInputMode.DetectBinary
            && !await left.StartsWithBinaryDataAsync().ConfigureAwait(false)
            && !await right.StartsWithBinaryDataAsync().ConfigureAwait(false))
            return null;

        TextInputFailure failure;
        if (left == right)
        {
            if (left.RecordReadFailure.Error is not { } error)
                return ByteComparisonKind.Equal;
            failure = new TextInputFailure(left, error);
        }
        else
        {
            var comparison = await CompareByteEqualityAsync(left, right, host.MemoryBudget).ConfigureAwait(false);
            if (comparison.ReadError is not { } readError)
                return comparison.Kind;
            failure = readError;
        }
        await ShellToolErrors.WritePathErrorAsync(
            host, standardError, command, failure.Input.DisplayName, failure.Error, cancellationToken).ConfigureAwait(false);
        return ByteComparisonKind.Incomplete;
    }

    public static async ValueTask<int> ReportComparisonAsync(
        ShellOutputBuffer output, ReadOnlyMemory<byte> left, ReadOnlyMemory<byte> right, ComparisonMessage message)
    {
        var equal = message == ComparisonMessage.Identical;
        await output.WriteAsync(message == ComparisonMessage.BinaryDifference ? "Binary files "u8.ToArray() : "Files "u8.ToArray()).ConfigureAwait(false);
        await output.WriteAsync(left).ConfigureAwait(false);
        await output.WriteAsync(" and "u8.ToArray()).ConfigureAwait(false);
        await output.WriteAsync(right).ConfigureAwait(false);
        await output.WriteAsync(equal ? " are identical\n"u8.ToArray() : " differ\n"u8.ToArray()).ConfigureAwait(false);
        await output.FlushAsync().ConfigureAwait(false);
        return output.Result.IsError ? 2 : equal ? 0 : 1;
    }

    public static ValueTask<ByteComparisonResult> CompareByteEqualityAsync(TextInput left, TextInput right, IMemoryBudget memoryBudget) =>
        CompareBytesCoreAsync(left, right, memoryBudget, ByteComparisonRange.Entire, ByteComparisonMode.EqualityOnly, reportDifferences: null);

    /// <summary>
    /// Reports unequal blocks at their zero-based byte offsets. Block memory is borrowed until
    /// the callback completes; its result stops comparison when the output closes or fails.
    /// </summary>
    public static ValueTask<ByteComparisonResult> CompareAllBytesAsync(
        TextInput left,
        TextInput right,
        IMemoryBudget memoryBudget,
        ByteComparisonRange range,
        Func<long, ReadOnlyMemory<byte>, ReadOnlyMemory<byte>, ValueTask<DescriptorWriteResult>> reportDifferences) =>
        CompareBytesCoreAsync(left, right, memoryBudget, range, ByteComparisonMode.AllDifferences, reportDifferences);

    private static async ValueTask<ByteComparisonResult> CompareBytesCoreAsync(
        TextInput left,
        TextInput right,
        IMemoryBudget memoryBudget,
        ByteComparisonRange range,
        ByteComparisonMode mode,
        Func<long, ReadOnlyMemory<byte>, ReadOnlyMemory<byte>, ValueTask<DescriptorWriteResult>>? reportDifferences)
    {
        if (range.Limit == 0)
            return new ByteComparisonResult(ByteComparisonKind.Equal, 0, 1, null, DescriptorWriteResult.Open);
        var capacity = (int)Math.Min(ByteComparisonBufferSize, Math.Max(range.Limit, Math.Max(range.SkipLeft, range.SkipRight)));
        using var memory = memoryBudget.Reserve(2L * capacity);
        var leftBuffer = new byte[capacity];
        var rightBuffer = new byte[capacity];
        var endsWithNewline = false;
        long byteOffset = 0;
        long lineNumber = 1;
        var leftLength = 0;
        var rightLength = 0;
        var leftIndex = 0;
        var rightIndex = 0;
        var leftReachedEnd = false;
        var rightReachedEnd = false;
        var hasDifferences = false;
        while (true)
        {
            var request = (int)Math.Min(capacity, range.Limit - byteOffset);
            if (request == 0)
                return new ByteComparisonResult(hasDifferences ? ByteComparisonKind.Different : ByteComparisonKind.Equal,
                    byteOffset, lineNumber, null, DescriptorWriteResult.Open);

            if (leftIndex >= leftLength && !leftReachedEnd)
            {
                var result = await ReadBlockAsync(left, leftBuffer, request, byteOffset == 0 ? range.SkipLeft : 0)
                    .ConfigureAwait(false);
                if (result.Error is { } error)
                {
                    return new ByteComparisonResult(
                        ByteComparisonKind.Incomplete,
                        byteOffset,
                        lineNumber,
                        new TextInputFailure(left, error),
                        DescriptorWriteResult.Open);
                }

                leftLength = result.BytesRead;
                leftIndex = 0;
                leftReachedEnd = result.ReachedEoF;
            }

            if (rightIndex >= rightLength && !rightReachedEnd)
            {
                var result = await ReadBlockAsync(right, rightBuffer, request, byteOffset == 0 ? range.SkipRight : 0)
                    .ConfigureAwait(false);
                if (result.Error is { } error)
                {
                    return new ByteComparisonResult(
                        ByteComparisonKind.Incomplete,
                        byteOffset,
                        lineNumber,
                        new TextInputFailure(right, error),
                        DescriptorWriteResult.Open);
                }

                rightLength = result.BytesRead;
                rightIndex = 0;
                rightReachedEnd = result.ReachedEoF;
            }

            var leftHasBytes = leftIndex < leftLength;
            var rightHasBytes = rightIndex < rightLength;
            if (!leftHasBytes && !rightHasBytes)
            {
                return new ByteComparisonResult(
                    hasDifferences ? ByteComparisonKind.Different : ByteComparisonKind.Equal,
                    byteOffset, lineNumber, ReadError: null, DescriptorWriteResult.Open);
            }

            if (!leftHasBytes || !rightHasBytes)
            {
                return new ByteComparisonResult(
                    leftHasBytes ? ByteComparisonKind.RightEndOfFile : ByteComparisonKind.LeftEndOfFile,
                    byteOffset,
                    lineNumber,
                    ReadError: null,
                    DescriptorWriteResult.Open) { EndsWithNewline = endsWithNewline };
            }

            var commonLength = Math.Min(
                leftLength - leftIndex,
                rightLength - rightIndex);
            var leftBlock = leftBuffer.AsMemory(leftIndex, commonLength);
            var rightBlock = rightBuffer.AsMemory(rightIndex, commonLength);
            if (!leftBlock.Span.SequenceEqual(rightBlock.Span))
            {
                if (mode == ByteComparisonMode.EqualityOnly)
                {
                    return new ByteComparisonResult(
                        ByteComparisonKind.Different,
                        ByteOffset: 0,
                        LineNumber: 0,
                        ReadError: null,
                        DescriptorWriteResult.Open);
                }

                if (reportDifferences is not null)
                {
                    hasDifferences = true;
                    var result = await reportDifferences(byteOffset, leftBlock, rightBlock).ConfigureAwait(false);
                    if (!result.CanAcceptMore)
                    {
                        return new ByteComparisonResult(
                            ByteComparisonKind.Different,
                            byteOffset, lineNumber, ReadError: null, result);
                    }
                }
                else
                {
                    for (var index = 0; index < commonLength; index++)
                    {
                        if (leftBlock.Span[index] == rightBlock.Span[index])
                            continue;

                        lineNumber += leftBlock.Span[..index].Count((byte)'\n');
                        return new ByteComparisonResult(
                            ByteComparisonKind.Different,
                            byteOffset + index,
                            lineNumber,
                            ReadError: null,
                            DescriptorWriteResult.Open) { FirstDifference = (leftBlock.Span[index], rightBlock.Span[index]) };
                    }
                }
            }

            if (mode == ByteComparisonMode.FirstDifferencePosition)
            {
                lineNumber += leftBlock.Span.Count((byte)'\n');
                endsWithNewline = leftBlock.Span[^1] == '\n';
            }
            byteOffset += commonLength;
            leftIndex += commonLength;
            rightIndex += commonLength;
        }

        static async ValueTask<ByteReadResult> ReadBlockAsync(TextInput input, byte[] buffer, int request, long skip)
        {
            while (skip > 0)
            {
                var skipped = await input.ReadBytesAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, skip)))
                    .ConfigureAwait(false);
                if (skipped.IsError)
                    return skipped;
                if (skipped.ReachedEoF)
                    return ByteReadResult.EndOfFile;
                skip -= skipped.BytesRead;
            }
            return await input.ReadBytesAsync(buffer.AsMemory(0, request)).ConfigureAwait(false);
        }
    }
}
