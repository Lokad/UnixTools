namespace Lokad.UnixTools.Tools;

internal enum SedAddressTermKind
{
    None,
    LineNumber,
    LastLine,
    Regex,
}

internal readonly struct SedAddressTerm
{
    private SedAddressTerm(SedAddressTermKind kind, int lineIndex, string pattern)
    {
        Kind = kind;
        LineIndex = lineIndex;
        Pattern = pattern;
    }

    internal SedAddressTermKind Kind { get; }

    internal int LineIndex { get; }

    internal string Pattern { get; }

    internal static SedAddressTerm None => default;

    internal static SedAddressTerm LineNumber(int lineNumber)
    {
        return new SedAddressTerm(SedAddressTermKind.LineNumber, lineNumber, string.Empty);
    }

    internal static SedAddressTerm LastLine()
    {
        return new SedAddressTerm(SedAddressTermKind.LastLine, 0, string.Empty);
    }

    internal static SedAddressTerm Regex(string pattern)
    {
        return new SedAddressTerm(SedAddressTermKind.Regex, 0, pattern);
    }
}

internal readonly struct SedAddress
{
    private SedAddress(SedAddressTerm start, SedAddressTerm end)
    {
        Start = start;
        End = end;
    }

    internal SedAddressTerm Start { get; }

    internal SedAddressTerm End { get; }

    internal bool HasStart => Start.Kind != SedAddressTermKind.None;

    internal bool HasEnd => End.Kind != SedAddressTermKind.None;

    internal static SedAddress None => default;

    internal static SedAddress Single(SedAddressTerm term)
    {
        return new SedAddress(term, SedAddressTerm.None);
    }

    internal static SedAddress Range(SedAddressTerm start, SedAddressTerm end)
    {
        return new SedAddress(start, end);
    }
}
