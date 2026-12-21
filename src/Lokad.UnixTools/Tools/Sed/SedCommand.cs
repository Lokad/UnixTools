using System;

namespace Lokad.UnixTools.Tools;

internal enum SedCommandKind
{
    Print,
    LineNumber,
    Hold,
    AppendHold,
    Get,
    AppendGet,
    Exchange,
    Clear,
    Delete,
    List,
    Quit,
    QuitSilent,
    Substitute,
    Insert,
    Append,
    Change,
    Label,
    Branch,
    BranchIfSubstituted,
    BranchIfNotSubstituted,
    Next,
    AppendNext,
    PrintFirst,
    DeleteFirst,
    Group,
}

internal readonly record struct SedSelector(
    SedAddress Address,
    IUnixCompiledRegex? StartRegex,
    IUnixCompiledRegex? EndRegex,
    bool Negated,
    int StateIndex);

internal readonly record struct SubstitutionFlags(long First, bool Global, bool Print);

internal readonly struct SedCommand
{
    private SedCommand(
        SedCommandKind kind,
        SedSelector selector,
        IUnixCompiledRegex? regex,
        ReadOnlyMemory<byte> replacement,
        ReadOnlyMemory<byte> text,
        SubstitutionFlags flags,
        int exitCode,
        int target,
        string label)
    {
        Kind = kind;
        Selector = selector;
        Regex = regex;
        Replacement = replacement;
        Text = text;
        Flags = flags;
        ExitCode = exitCode;
        Target = target;
        Label = label;
    }

    internal SedCommandKind Kind { get; }

    internal SedSelector Selector { get; }

    internal IUnixCompiledRegex? Regex { get; }

    internal ReadOnlyMemory<byte> Replacement { get; }

    internal ReadOnlyMemory<byte> Text { get; }

    internal SubstitutionFlags Flags { get; }

    internal int ExitCode { get; }

    internal int Target { get; }

    internal string Label { get; }

    internal SedCommand WithTarget(int target) =>
        new(Kind, Selector, Regex, Replacement, Text, Flags, ExitCode, target, Label);

    internal static SedCommand Control(SedCommandKind kind, SedSelector selector, string label) =>
        new(kind, selector, null, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, default, 0, -1, label);

    internal static SedCommand Print(SedSelector selector)
    {
        return new SedCommand(SedCommandKind.Print, selector, null, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, default, 0, -1, string.Empty);
    }

    internal static SedCommand Delete(SedSelector selector)
    {
        return new SedCommand(SedCommandKind.Delete, selector, null, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, default, 0, -1, string.Empty);
    }

    internal static SedCommand List(SedSelector selector)
    {
        return new SedCommand(SedCommandKind.List, selector, null, ReadOnlyMemory<byte>.Empty, ReadOnlyMemory<byte>.Empty, default, 0, -1, string.Empty);
    }

    internal static SedCommand Quit(SedSelector selector, bool silent, int exitCode)
    {
        return new SedCommand(
            silent ? SedCommandKind.QuitSilent : SedCommandKind.Quit,
            selector,
            null,
            ReadOnlyMemory<byte>.Empty,
            ReadOnlyMemory<byte>.Empty,
            default,
            exitCode, -1, string.Empty);
    }

    internal static SedCommand Substitute(
        SedSelector selector,
        IUnixCompiledRegex regex,
        ReadOnlyMemory<byte> replacement,
        SubstitutionFlags flags)
    {
        return new SedCommand(
            SedCommandKind.Substitute,
            selector,
            regex,
            replacement,
            ReadOnlyMemory<byte>.Empty,
            flags,
            0, -1, string.Empty);
    }

    internal static SedCommand Insert(SedSelector selector, ReadOnlyMemory<byte> text)
    {
        return new SedCommand(SedCommandKind.Insert, selector, null, ReadOnlyMemory<byte>.Empty, text, default, 0, -1, string.Empty);
    }

    internal static SedCommand Append(SedSelector selector, ReadOnlyMemory<byte> text)
    {
        return new SedCommand(SedCommandKind.Append, selector, null, ReadOnlyMemory<byte>.Empty, text, default, 0, -1, string.Empty);
    }

    internal static SedCommand Change(SedSelector selector, ReadOnlyMemory<byte> text)
    {
        return new SedCommand(SedCommandKind.Change, selector, null, ReadOnlyMemory<byte>.Empty, text, default, 0, -1, string.Empty);
    }
}
