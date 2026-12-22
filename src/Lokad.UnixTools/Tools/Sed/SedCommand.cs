using System;
using Lokad.UnixTools.Hosting.Helpers;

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
    FileName,
    Next,
    AppendNext,
    PrintFirst,
    DeleteFirst,
}

internal readonly record struct SedSelector(
    SedAddress Address,
    IUnixCompiledRegex? StartRegex,
    IUnixCompiledRegex? EndRegex,
    bool Negated);

internal readonly record struct SubstitutionFlags(long First, bool Global, bool Print);

internal enum SedBranch { Always, IfSubstituted, IfNotSubstituted }
internal enum SedReadAction { AppendFile, PrependFile, AppendRecord }
internal enum SedTextAction { Insert, Append, Change }

/// <summary>Executable sed instructions. Branches refer to positions in the final program.</summary>
internal abstract record SedCommand(SedSelector Selector)
{
    internal sealed record Simple(SedSelector Selector, SedCommandKind Kind) : SedCommand(Selector);
    internal sealed record ListLine(SedSelector Selector, long? Width) : SedCommand(Selector);
    internal sealed record Group(SedSelector Selector, int End) : SedCommand(Selector);
    internal sealed record Jump(SedSelector Selector, SedBranch Condition, int Target) : SedCommand(Selector);
    internal sealed record Quit(SedSelector Selector, bool Silent, int ExitCode) : SedCommand(Selector);
    internal sealed record Text(SedSelector Selector, SedTextAction Action, ReadOnlyMemory<byte> Content)
        : SedCommand(Selector);
    internal sealed record Translate(SedSelector Selector, SedTranslation Translation) : SedCommand(Selector);
    internal sealed record Read(SedSelector Selector, ResolvedPath Source, SedReadAction Action) : SedCommand(Selector);
    internal sealed record Write(SedSelector Selector, NamedOutput Target, bool First) : SedCommand(Selector);
    internal sealed record Substitute(SedSelector Selector, IUnixCompiledRegex Regex,
        SedReplacement Replacement, SubstitutionFlags Flags, NamedOutput? Target) : SedCommand(Selector);
}
