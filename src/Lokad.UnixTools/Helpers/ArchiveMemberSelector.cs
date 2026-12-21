using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Helpers;

internal enum ArchiveMemberSelection { Include, Skip, Conflict }

internal enum ArchiveMemberNaming { PreservePaths, PreserveOccurrences, FileNamesOnly }

/// <summary>Excludes the output archive and resolves collisions in preserved paths or flattened file names.</summary>
internal sealed class ArchiveMemberSelector
{
    private readonly bool _recursive;
    private readonly bool _preserveOccurrences;
    private readonly ShellPath? _output;
    private FileIdentity? _outputIdentity;
    private bool _outputInspected;
    private readonly Dictionary<string, List<ResolvedPath>> _roots = new(StringComparer.Ordinal);
    private readonly string[] _sortedRoots = [];
    private readonly Dictionary<FilePathLookup, int> _rootOrder = [];
    private readonly Dictionary<string, FileIdentity?>? _flatFiles;

    public ArchiveMemberSelector(
        IReadOnlyList<ResolvedPath> roots, ShellPath currentDirectory, bool recursive, ShellPath? output,
        ArchiveMemberNaming naming)
    {
        _recursive = recursive;
        _preserveOccurrences = naming == ArchiveMemberNaming.PreserveOccurrences;
        _output = output;
        if (naming == ArchiveMemberNaming.FileNamesOnly)
        {
            // Disjoint source roots can collide after flattening, even below one directory.
            // ZIP admits this index alongside its retained archive entries.
            _flatFiles = new(StringComparer.Ordinal);
            return;
        }
        if (roots.Count < 2)
            return;
        // Under one canonical base, ZIP has already pruned duplicates and TAR
        // deliberately preserves every occurrence of the same input.
        var firstBaseIsRoot = ArchiveMemberPath.GetArchiveBase(roots[0], currentDirectory).IsRoot;
        if (roots.All(root => root.Lookup.Path == root.Absolute.Path
            && ArchiveMemberPath.GetArchiveBase(root, currentDirectory).IsRoot == firstBaseIsRoot))
            return;

        foreach (var root in roots)
        {
            // The index compares distinct sources. The caller still visits every occurrence.
            if (!_rootOrder.TryAdd(root.Lookup, _rootOrder.Count))
                continue;
            var name = ArchiveMemberPath.GetArchiveName(root, root.Absolute, currentDirectory).ToString();
            if (!_roots.TryGetValue(name, out var inputs))
                _roots.Add(name, inputs = []);
            inputs.Add(root);
        }
        _sortedRoots = _roots.Keys.Order(StringComparer.Ordinal).ToArray();
        for (var i = 0; i < _sortedRoots.Length; i++)
        {
            var name = _sortedRoots[i];
            if (_roots[name].Count > 1 || name.Length == 0 || HasDescendantRoot(name))
                return;
        }
        // Disjoint member roots need no per-entry checks. Retain roots, never visited members.
        _roots = new(StringComparer.Ordinal);
        _sortedRoots = [];
        _rootOrder.Clear();
    }

    public async Task<ArchiveMemberSelection> SelectAsync(
        IShellHost host, ResolvedPath root, FileTreeEntry entry, ReadOnlyMemory<char> name,
        CancellationToken cancellationToken)
    {
        if (!entry.IsDirectory && _output is { } output)
        {
            // Successful lookup makes dots and extra separators harmless; '..' still needs identity.
            if (entry.Path.Path == output.Path
                && PathResolution.GetTraversalKey(entry.Lookup, entry.Path) == output.Path)
                return ArchiveMemberSelection.Skip;
            if (entry.Metadata.Identity is { } identity)
            {
                if (!_outputInspected)
                {
                    var info = await host.GetPathInfoAsync(new FilePathLookup(output, FileLinkFollowing.Follow), FilePathInfoRequest.Metadata, cancellationToken).ConfigureAwait(false);
                    _outputIdentity = info.Kind == FilePathKind.Missing ? null : info.Metadata.Identity;
                    _outputInspected = true;
                }
                if (identity == _outputIdentity)
                    return ArchiveMemberSelection.Skip;
            }
        }
        if (name.IsEmpty)
            return ArchiveMemberSelection.Skip;
        if (_flatFiles is { } files)
        {
            if (entry.IsDirectory)
                return ArchiveMemberSelection.Skip;
            var key = name.ToString();
            if (files.TryGetValue(key, out var identity))
                return identity is not null && identity == entry.Metadata.Identity
                    ? ArchiveMemberSelection.Skip : ArchiveMemberSelection.Conflict;
            files.Add(key, entry.Metadata.Identity);
            return ArchiveMemberSelection.Include;
        }
        if (_roots.Count == 0)
            return ArchiveMemberSelection.Include;

        // An explicitly selected descendant needs this name to be a directory,
        // even when traversal never emits that parent directory as a member.
        if (!entry.IsDirectory && HasDescendantRoot(name.Span))
            return ArchiveMemberSelection.Conflict;

        // Match destination ancestors, then append the suffix to each original lookup.
        // Several physical roots can share a normalized member prefix.
        var selection = ArchiveMemberSelection.Include;
        var order = _rootOrder[root.Lookup];
        var length = name.Length;
        while (true)
        {
            if (_roots.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(name.Span[..length], out var inputs))
            {
                foreach (var other in inputs)
                {
                    if (other.Lookup == root.Lookup)
                        continue;
                    var path = length == name.Length ? other
                        : other.Descendant(name.Span[(length == 0 ? 0 : length + 1)..].ToString());
                    var resolution = (await host.ResolvePathsAsync([path.Lookup], entry.Metadata.Identity is null
                        ? FilePathInfoRequest.KindOnly : FilePathInfoRequest.Metadata, FileSnapshotRequest.None,
                        cancellationToken).ConfigureAwait(false))[0];
                    if (resolution.Error is { } error)
                    {
                        // A synthesized descendant cannot match below a file. Explicit roots
                        // are still validated when they are visited by the walker.
                        if (_preserveOccurrences || length != name.Length && error.Kind == OperationErrorKind.NotDirectory)
                            continue;
                        throw new ShellPathInfoException(path.Lookup, error);
                    }
                    var info = resolution.Info;
                    if (info.Kind == FilePathKind.Missing)
                        continue;
                    if (path.Lookup == entry.Lookup
                        || entry.Metadata.Identity is { } identity && identity == info.Metadata.Identity
                        || _preserveOccurrences && PathResolution.GetTraversalKey(path.Lookup, path.Absolute)
                            == PathResolution.GetTraversalKey(entry.Lookup, entry.Path))
                    {
                        // ZIP keeps the first root's member. Still inspect other
                        // roots so a duplicate cannot hide a conflict.
                        if (!_preserveOccurrences && _rootOrder[other.Lookup] < order)
                            selection = ArchiveMemberSelection.Skip;
                        continue;
                    }
                    // Directory entries can merge; a file at the same destination cannot.
                    if (!entry.IsDirectory || info.Kind != FilePathKind.Directory)
                        return ArchiveMemberSelection.Conflict;
                }
            }

            if (!_recursive || length == 0)
                return selection;
            length = Math.Max(0, name.Span[..length].LastIndexOf('/'));
        }
    }

    private bool HasDescendantRoot(ReadOnlySpan<char> name)
    {
        var prefix = string.Concat(name, "/");
        var index = Array.BinarySearch(_sortedRoots, prefix, StringComparer.Ordinal);
        if (index < 0)
            index = ~index;
        return index < _sortedRoots.Length && _sortedRoots[index].StartsWith(prefix, StringComparison.Ordinal);
    }
}
