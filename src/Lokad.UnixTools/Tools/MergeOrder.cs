using System;
using Lokad.Cli;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

internal enum OrderCheck { Automatic, Always, Never }

/// <summary>Tracks the previous key in each retained input stream of a two-way merge.</summary>
internal sealed class MergeOrder(OrderCheck check, bool ignoreCase)
{
    private readonly ReadOnlyMemory<byte>[] _previous = new ReadOnlyMemory<byte>[2];
    private readonly bool[] _descending = new bool[2];
    private readonly bool[] _reported = new bool[2];

    public bool SawUnpaired { get; set; }
    public bool HasError => _reported[0] || _reported[1];
    public bool ShouldStop => HasError && check == OrderCheck.Always;

    /// <summary>Record only the transition into the current key. No extra record is retained.</summary>
    public void Observe(int index, ReadOnlyMemory<byte> key)
    {
        if (check == OrderCheck.Never || _reported[index])
            return;
        _descending[index] = Compare(_previous[index], key) > 0;
        _previous[index] = key;
    }

    /// <summary>Claim a diagnostic at most once per input, when the caller checks the latest transition.</summary>
    public bool TryReportDisorder(int index)
    {
        if (!_descending[index] || (check == OrderCheck.Automatic && !SawUnpaired))
            return false;
        _reported[index] = true;
        Release(index);
        return true;
    }

    /// <summary>Join checks order immediately when looking ahead to the next group.</summary>
    public bool IsFirstDisorder(int index, ReadOnlyMemory<byte> key)
    {
        Observe(index, key);
        return TryReportDisorder(index);
    }

    public void Release(int index)
    {
        _previous[index] = default;
        _descending[index] = false;
    }

    public int Compare(ReadOnlyMemory<byte> left, ReadOnlyMemory<byte> right) => ignoreCase
        ? ByteMemoryComparer.CompareAsciiIgnoreCase(left.Span, right.Span)
        : ByteMemoryComparer.Compare(left.Span, right.Span);

    /// <summary>Retain the last explicit policy, respecting option values and the end-of-options marker.</summary>
    public static OrderCheck Select(OrderCheck current, ITokenizedArguments token) => token switch
    {
        LongArg { Name: "check-order" } => OrderCheck.Always,
        LongArg { Name: "nocheck-order" } => OrderCheck.Never,
        _ => current
    };
}
