namespace Lokad.UnixTools.Tools;

internal enum SedAddressTermKind
{
    None,
    LineNumber,
    Periodic,
    Relative,
    NextMultiple,
    LastLine,
    Regex,
}

internal readonly struct SedAddressTerm
{
    private SedAddressTerm(SedAddressTermKind kind, long number, long step, string pattern)
    {
        Kind = kind;
        Number = number;
        Step = step;
        Pattern = pattern;
    }

    internal SedAddressTermKind Kind { get; }
    internal long Number { get; }
    internal long Step { get; }
    internal string Pattern { get; }
    internal SedRegexOptions Options { get; private init; }

    internal static SedAddressTerm None => default;
    internal static SedAddressTerm LineNumber(long number, long step) =>
        new(step == 0 ? SedAddressTermKind.LineNumber : SedAddressTermKind.Periodic, number, step, string.Empty);
    internal static SedAddressTerm Relative(long count) =>
        new(SedAddressTermKind.Relative, count, 0, string.Empty);
    internal static SedAddressTerm NextMultiple(long step) =>
        new(SedAddressTermKind.NextMultiple, 0, step, string.Empty);
    internal static SedAddressTerm LastLine() => new(SedAddressTermKind.LastLine, 0, 0, string.Empty);
    internal static SedAddressTerm Regex(string pattern, SedRegexOptions options) =>
        new(SedAddressTermKind.Regex, 0, 0, pattern) { Options = options };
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
