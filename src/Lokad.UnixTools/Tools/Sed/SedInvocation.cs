using System;
using System.Collections.Generic;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Tools;

internal enum SedScriptSourceKind
{
    Inline,
    File,
}

internal readonly struct SedScriptSource
{
    private SedScriptSource(SedScriptSourceKind kind, ReadOnlyMemory<byte> script, ResolvedPath path)
    {
        Kind = kind;
        Script = script;
        Path = path;
    }

    internal SedScriptSourceKind Kind { get; }

    internal ReadOnlyMemory<byte> Script { get; }

    internal ResolvedPath Path { get; }

    internal static SedScriptSource Inline(ReadOnlyMemory<byte> script)
    {
        return new SedScriptSource(SedScriptSourceKind.Inline, script, default);
    }

    internal static SedScriptSource File(ResolvedPath path)
    {
        return new SedScriptSource(SedScriptSourceKind.File, ReadOnlyMemory<byte>.Empty, path);
    }
}

internal sealed record SedInvocation(
    IReadOnlyList<ResolvedPath> Paths,
    IReadOnlyList<SedScriptSource> Scripts,
    ReadOnlyMemory<byte> ErrorMessage,
    FileDescriptor StdIn,
    FileDescriptor StdOut,
    FileDescriptor StdErr,
    string? BackupSuffix,
    bool Separate,
    byte Terminator,
    bool SuppressAutoPrint,
    UnixRegexSyntax RegexMode,
    bool ShowHelp)
{
    internal bool InPlace => BackupSuffix != null;
    internal bool SeparateInputs => Separate || InPlace;
}
