using System;
using System.Collections.Generic;
using System.Text;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;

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

/// <summary>Resolves the final -i argument against the caller's working directory.</summary>
internal sealed class SedInPlaceEdit(string suffix, ShellPath directory)
{
    private readonly int _stars = suffix.AsSpan().Count('*');

    internal OperationError? ResolveBackup(ResolvedPath input, IMemoryBudget memory, out ResolvedPath? backup)
    {
        backup = null;
        if (suffix is "" or "*")
            return null;

        // Bound expansion before allocating. The operand here is the original argument,
        // including its directory components and any leading "./".
        var characters = Encoding.UTF8.GetCharCount(input.Display.Span);
        var length = suffix.Length - _stars + (long)Math.Max(1, _stars) * characters;
        if (length > PathResolution.MaximumPathCharacters)
            return new OperationError(PathResolution.PathLimitMessage + "\n");
        memory.Reserve(256 + 16 * (length + directory.Path.Length));
        var operand = Utf8Text.Decode(input.Display);
        var name = _stars == 0 ? operand + suffix : suffix.Replace("*", operand, StringComparison.Ordinal);
        if (!PathResolution.FitsPathLimits(name.StartsWith('/') ? "" : directory.Path, name))
            return new OperationError(PathResolution.PathLimitMessage + "\n");
        if (!PathResolution.TryResolveArgument(name, directory, out var resolved))
            return new OperationError("invalid backup path\n");
        if (resolved.Absolute.Equals(input.Absolute))
            return new OperationError("backup would overwrite the input\n");
        backup = resolved.WithLinkFollowing(FileLinkFollowing.NoFollow);
        return null;
    }
}

internal sealed record SedInvocation(
    IReadOnlyList<ResolvedPath> Paths,
    IReadOnlyList<SedScriptSource> Scripts,
    ReadOnlyMemory<byte> ErrorMessage,
    FileDescriptor StdIn,
    FileDescriptor StdOut,
    FileDescriptor StdErr,
    ShellPath Directory,
    bool Sandbox,
    SedInPlaceEdit? Edit,
    bool Separate,
    byte Terminator,
    long ListWidth,
    bool Unbuffered,
    bool SuppressAutoPrint,
    UnixRegexSyntax RegexMode,
    bool ShowHelp)
{
    internal bool InPlace => Edit != null;
    internal bool SeparateInputs => Separate || InPlace;
}
