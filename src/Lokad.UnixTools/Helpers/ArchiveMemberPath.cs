using System;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Helpers;
using Lokad.UnixTools.Hosting.Files;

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

    // A validated member is a lexical descendant. Keep the extraction operand's
    // original traversal for every operation on that descendant.
    public static FilePathLookup Lookup(ResolvedPath root, ShellPath member, FileLinkFollowing follow)
    {
        if (root.Lookup.Path == root.Absolute.Path)
            return new FilePathLookup(member, follow);
        if (root.Absolute.Equals(member))
            return root.WithLinkFollowing(follow).Lookup;
        var suffix = member.Path[(root.Absolute.IsRoot ? 1 : root.Absolute.Path.Length + 1)..];
        return new FilePathLookup(root.Lookup.EntryPath.Resolve(RawShellPath.Parse(suffix)), follow);
    }

    // The host has already resolved the extraction root. Only create directories beneath it.
    public static async Task<OperationError?> EnsureDirectoriesAsync(
        IShellHost host, ResolvedPath root, ShellPath directory, CancellationToken token)
    {
        if (directory.Equals(root.Absolute))
            return null;
        var prefix = root.Lookup.Path.AsSpan().TrimEnd('/').Length;
        foreach (var step in Lookup(root, directory, FileLinkFollowing.Follow).CreationSteps())
        {
            if (step.Path.Length <= prefix)
                continue;
            token.ThrowIfCancellationRequested();
            if (await host.CreateDirectoryAsync(step, token).ConfigureAwait(false) is DirectoryCreationResult.Failed error)
                return error.Error;
        }
        return null;
    }

    public static string NormalizeMemberName(string name) => name.Trim('/');

    // Callers check combined path limits before resolution allocates path segments.
    public static ShellPath? TryResolveMember(string name, ShellPath destination)
    {
        if (name.Length > 0 && name[0] == '/')
            return null;

        var normalized = NormalizeMemberName(name);
        return normalized.Length == 0 ? destination : destination.TryDescendant(normalized);
    }
}
