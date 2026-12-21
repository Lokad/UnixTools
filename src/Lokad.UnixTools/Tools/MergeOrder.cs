using System;
using System.Collections.Generic;
using Lokad.Cli;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

internal enum OrderCheck { Automatic, Always, Never }

/// <summary>Tracks the previous key in each retained input stream of a two-way merge.</summary>
internal sealed class MergeOrder(OrderCheck check)
{
    private readonly ReadOnlyMemory<byte>[] _previous = new ReadOnlyMemory<byte>[2];
    private readonly bool[] _reported = new bool[2];

    public bool SawUnpaired { get; set; }
    public bool HasError => _reported[0] || _reported[1];
    public bool ShouldStop => HasError && check == OrderCheck.Always;

    /// <summary>Tests adjacent keys only after a mismatch in automatic mode, once per disordered input.</summary>
    public bool IsFirstDisorder(int index, ReadOnlyMemory<byte> key)
    {
        if (check == OrderCheck.Never || _reported[index])
            return false;
        var previous = _previous[index];
        _previous[index] = key;
        if ((check == OrderCheck.Automatic && !SawUnpaired)
            || ByteMemoryComparer.Compare(previous.Span, key.Span) <= 0)
            return false;
        _reported[index] = true;
        _previous[index] = default;
        return true;
    }

    public void Release(int index) => _previous[index] = default;

    /// <summary>Retain the last explicit policy, respecting option values and the end-of-options marker.</summary>
    public static TokenizedArguments Tokenize<TArgs>(IReadOnlyList<string> text, out OrderCheck order)
        where TArgs : ICliParsed<TArgs>
    {
        var tokens = TextToolIO.TokenizeArguments<TArgs>(text);
        var arguments = new List<ITokenizedArguments>(text.Count);
        order = OrderCheck.Automatic;
        while (tokens.Shift() is { } token)
        {
            order = token switch
            {
                LongArg { Name: "check-order" } => OrderCheck.Always,
                LongArg { Name: "nocheck-order" } => OrderCheck.Never,
                _ => order
            };
            arguments.Add(token);
        }
        return new TokenizedArguments(arguments);
    }
}
