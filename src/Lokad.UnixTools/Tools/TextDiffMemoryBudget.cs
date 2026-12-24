using System;
using System.Collections.Generic;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

/// <summary>Bounds retained inputs and comparison workspace for diff and sdiff.</summary>
internal sealed class TextDiffMemoryBudget(IMemoryBudget budget) : IDisposable
{

    private const int InputCount = 2;

    private readonly MemoryCapacity _memory = new(budget, SequenceDiff.EstimateTextWorkspaceBytes(0));

    private HashSet<DelimitedRecord>? _prefix;
    private long _prefixBytes;
    internal IReadOnlySet<DelimitedRecord>? PrefixValues => _prefix;

    // GNU trims byte-identical ends before discounting lines unique to one
    // file. Remember shared values after the first spelling difference, even
    // when the prefix itself streams away. Bound this hint to one read window.
    internal void ObservePrefix(DelimitedRecord left, DelimitedRecord right, DelimitedRecordEqualityComparer comparer)
    {
        if (_prefix == null && DelimitedRecordEqualityComparer.Exact.Equals(left, right))
            return;
        var bytes = 192L + left.Content.Length;
        if (_prefixBytes + bytes > DelimitedRecordReader.RawReadBufferSize || _prefix?.Contains(left) == true)
            return;
        Reserve(bytes);
        _prefixBytes += bytes;
        _prefix ??= new(comparer);
        _prefix.Add(left with { Content = left.Content.ToArray() });
    }

    public void Reserve(long bytes)
    {
        _memory.Grow(bytes);
    }

    public void ReserveRecords(int count) =>
        Reserve(SequenceDiff.EstimateTextWorkspaceBytes(count) - SequenceDiff.EstimateTextWorkspaceBytes(0));

    public void ReserveExistingRecord(DelimitedRecord record) =>
        Reserve(DelimitedRecordReader.GetRetainedMemoryBytes(record.Content));

    public void ResetForStreamingPrefix(long retainedBytes, int retainedRecordCount)
    {
        // Preserve readers, records and context in one resize: another consumer can
        // acquire any released allowance before a subsequent reservation.
        _memory.Resize(SequenceDiff.EstimateTextWorkspaceBytes(retainedRecordCount)
            + InputCount * DelimitedRecordReader.RawReadBufferMemoryBytes
            + retainedBytes + _prefixBytes);
    }

    public void Dispose() => _memory.Dispose();
}
