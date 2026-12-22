using System.Text;
using System.Text.Unicode;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tools;

/// <summary>Bounded Git-style control files and the glob representation shared by rg and tree.</summary>
internal static class IgnoreFiles
{
    internal sealed record IgnoreList(int Start, IReadOnlyList<PathGlob> Rules, IgnoreList? Parent)
    {
        internal static int RelativeStart(ResolvedPath directory) =>
            directory.Display.Length + (directory.Display.IsEmpty || directory.Display.Span[^1] == (byte)'/' ? 0 : 1);
    }

    internal enum GlobTarget { Basename, Path }
    internal enum GlobAction { Include, Exclude }
    internal enum GlobScope { FilesAndDirectories, DirectoriesOnly }
    internal readonly record struct PathGlob(
        ByteGlobPattern Pattern, GlobTarget Target, GlobAction Action, GlobScope Scope, ByteGlobCaseSensitivity Sensitivity)
    {
        internal bool Matches(ReadOnlySpan<byte> name, ReadOnlySpan<byte> relative, CancellationToken token) =>
            ByteGlobMatcher.IsMatch(Pattern, Target == GlobTarget.Path ? relative : name,
                Sensitivity, ByteGlobSeparatorMode.RequireGlobStar, token);
    }

    internal static PathGlob CompileGlob(string pattern, GlobAction action, bool ignoreCase)
    {
        var scope = pattern.EndsWith('/') ? GlobScope.DirectoriesOnly : GlobScope.FilesAndDirectories;
        if (scope == GlobScope.DirectoriesOnly)
            pattern = pattern[..^1];
        var target = pattern.Contains('/') ? GlobTarget.Path : GlobTarget.Basename;
        // rg's trailing /** requires a descendant; the shared matcher allows zero segments.
        if (pattern.EndsWith("/**", StringComparison.Ordinal))
            pattern += "/*";
        if (pattern.StartsWith('/'))
            pattern = pattern[1..];
        var compiled = ByteGlobMatcher.CompileRipgrep(Utf8Text.Encode(pattern));
        return new PathGlob(compiled, target, action, scope,
            ignoreCase ? ByteGlobCaseSensitivity.AsciiInsensitive : ByteGlobCaseSensitivity.Sensitive);
    }

    internal static async Task<(ResolvedPath Path, IReadOnlyList<PathGlob> Rules, OperationError? Error)>
        LoadRepositoryExcludeAsync(IShellHost host, ResolvedPath directory, bool ignoreCase,
            IMemoryBudget memory, CancellationToken cancellationToken)
    {
        // The caller observed a .git directory in this listing. Never interpret
        // gitdir pointers, chase control links or open a FIFO.
        if (!directory.TryChild(".git", FileLinkFollowing.NoFollow, out var marker) ||
            !marker.TryChild("info", FileLinkFollowing.NoFollow, out var info) ||
            !info.TryChild("exclude", FileLinkFollowing.NoFollow, out var exclude))
            return (directory, [], DirectoryEntry.InvalidName);
        var parent = (await host.ResolvePathsAsync([info.Lookup], FilePathInfoRequest.KindOnly,
            FileSnapshotRequest.None, cancellationToken).ConfigureAwait(false))[0];
        if (parent.Error is { } infoError)
            return (info, [], infoError);
        if (parent.Info.Kind != FilePathKind.Directory)
            return (info, [], null);
        var file = await host.ResolveFileAsync(exclude.Lookup, cancellationToken).ConfigureAwait(false);
        if (file.Error is { } excludeError)
            return (exclude, [], excludeError);
        if (file.Info.Kind != FilePathKind.File)
            return (exclude, [], null);
        var (compiled, failure) = await LoadIgnoreFileAsync(host, exclude, file.File,
            ignoreCase, memory, cancellationToken).ConfigureAwait(false);
        return (exclude, compiled, failure);
    }

    internal static async Task<(IReadOnlyList<PathGlob> Rules, OperationError? Error)> LoadIgnoreFileAsync(
        IShellHost host, ResolvedPath path, FileSnapshotResult? captured, bool ignoreCase,
        IMemoryBudget memory, CancellationToken token)
    {
        var loader = new SearchPatternLoader(memory);
        var opened = await host.OpenFileAsync(path.Lookup, captured, token).ConfigureAwait(false);
        try
        {
            if (await loader.LoadOwnedAsync(host, opened, token).ConfigureAwait(false) is { } failure)
                return ([], failure);
        }
        catch (SearchPatternLoader.LimitExceededException)
        {
            return ([], new OperationError("ignore file exceeds the limit of 1MiB or 4096 lines\n"));
        }
        var lines = loader.ReserveCompilation();
        var compiled = new List<PathGlob>(lines.Count);
        foreach (var line in lines)
        {
            token.ThrowIfCancellationRequested();
            if (TryParseIgnore(line.Span, ignoreCase, out var glob))
                compiled.Add(glob);
        }
        return (compiled, null);
    }

    private static bool TryParseIgnore(ReadOnlySpan<byte> line, bool ignoreCase, out PathGlob glob)
    {
        glob = default;
        if (line.EndsWith("\r"u8))
            line = line[..^1];
        while (line.EndsWith(" "u8) && !line.EndsWith("\\ "u8))
            line = line[..^1];
        if (line.IsEmpty || line[0] == '#' || !Utf8.IsValid(line))
            return false;
        var negate = line[0] == '!';
        if (negate)
            line = line[1..];
        if (line.IsEmpty || line.SequenceEqual("/"u8))
            return false;

        var text = Encoding.UTF8.GetString(line);
        glob = CompileGlob(text, negate ? GlobAction.Include : GlobAction.Exclude, ignoreCase);
        return true;
    }
}
