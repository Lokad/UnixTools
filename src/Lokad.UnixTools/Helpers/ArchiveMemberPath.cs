using System;
using System.Collections.Generic;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Helpers;

/// <summary> Converts and validates paths crossing the archive-member boundary. </summary>
internal static class ArchiveMemberPath
{
    // Relative operands below the working directory keep their relative prefixes.
    // Absolute operands and inputs outside that directory retain root-relative names,
    // so parent operands never introduce traversal segments into archive members.
    // Return a canonical path view so callers can check limits before allocating.
    public static ReadOnlyMemory<char> GetArchiveName(
        ResolvedPath root, ShellPath path, ShellPath currentDirectory)
    {
        var archiveBase = GetArchiveBase(root, currentDirectory);
        if (path.Path == archiveBase.Path)
            return ReadOnlyMemory<char>.Empty;

        return path.Path.AsMemory(archiveBase.IsRoot ? 1 : archiveBase.Path.Length + 1);
    }

    public static ShellPath GetArchiveBase(ResolvedPath root, ShellPath currentDirectory) =>
        root.Display.Span.StartsWith("/"u8) || !currentDirectory.IsEqualToOrParentOf(root.Absolute)
            ? ShellPath.Root
            : currentDirectory;

    public static string NormalizeMemberName(string name) => name.Trim('/');

    // Callers check combined path limits before resolution allocates path segments.
    public static ShellPath? TryResolveMember(string name, ShellPath destination)
    {
        if (name.Length > 0 && name[0] == '/')
            return null;

        var normalized = NormalizeMemberName(name);
        return normalized.Length == 0 ? destination : destination.TryDescendant(normalized);
    }

    public static bool MatchesMember(string name, IReadOnlyList<string> filters)
    {
        if (filters.Count == 0)
            return true;

        var normalizedName = name.AsSpan().Trim('/');
        foreach (var filter in filters)
        {
            if (MatchesNormalizedMember(normalizedName, filter.AsSpan().Trim('/')))
                return true;
        }

        return false;
    }

    /// <summary>Matches a literal member or directory prefix after the caller trims surrounding slashes.</summary>
    public static bool MatchesNormalizedMember(ReadOnlySpan<char> name, ReadOnlySpan<char> filter) =>
        !filter.IsEmpty && (name.SequenceEqual(filter)
            || name.Length > filter.Length && name.StartsWith(filter, StringComparison.Ordinal)
                && name[filter.Length] == '/');
}
