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

internal sealed class SedInvocation
{
    internal SedInvocation(
        IReadOnlyList<ResolvedPath> paths,
        IReadOnlyList<SedScriptSource> scripts,
        ReadOnlyMemory<byte> errorMessage,
        FileDescriptor stdIn,
        FileDescriptor stdOut,
        FileDescriptor stdErr,
        bool inPlace,
        string inPlaceBackupSuffix,
        bool suppressAutoPrint,
        UnixRegexSyntax regexMode,
        bool showHelp)
    {
        Paths = paths;
        Scripts = scripts;
        ErrorMessage = errorMessage;
        StdIn = stdIn;
        StdOut = stdOut;
        StdErr = stdErr;
        InPlace = inPlace;
        InPlaceBackupSuffix = inPlaceBackupSuffix;
        SuppressAutoPrint = suppressAutoPrint;
        RegexMode = regexMode;
        ShowHelp = showHelp;
    }

    internal IReadOnlyList<ResolvedPath> Paths { get; }

    internal IReadOnlyList<SedScriptSource> Scripts { get; }

    internal ReadOnlyMemory<byte> ErrorMessage { get; }

    internal FileDescriptor StdIn { get; }

    internal FileDescriptor StdOut { get; }

    internal FileDescriptor StdErr { get; }

    internal bool InPlace { get; }

    internal string InPlaceBackupSuffix { get; }

    internal bool SuppressAutoPrint { get; }

    internal UnixRegexSyntax RegexMode { get; }

    internal bool ShowHelp { get; }
}
