using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.ContentAddr;

namespace Lokad.UnixTools.Tree;

public sealed partial class FileTree
{
    // Tree nodes, name storage, dictionary capacity/merge overlap, and an ordinary
    // listing's entries and snapshot handles. Keep this coarse, with one tree owner.
    // TODO: Charge provider caches and separately retained listings to their owners;
    // this estimate covers only storage owned by the tree.
    private const int EntryOverheadBytes = 512;

    private static long EstimateEntryBytes(string name) => EntryOverheadBytes + (long)sizeof(char) * name.Length;

    /// <summary>
    /// Root of the new source-backed tree model. Public operations are still routed through the
    /// compatibility implementation for now, but this state is populated from the constructor so
    /// later refactors can switch over incrementally.
    /// </summary>
    private readonly SourceDirectoryNode _sourceRootNode = SourceDirectoryNode.CreateRoot();

    private abstract class SourceNode(string name)
    {
        private object? _identityToken;

        public string Name { get; } = name;

        // Retained across content changes; moving the live object releases its source-path identity.
        public object IdentityToken
        {
            get => _identityToken ??= new object();
            set => _identityToken = value;
        }

        public DateTimeOffset? StatusChangedAt { get; set; }

        public DateTimeOffset ModifiedAt { get; set; }

        public bool IsLoaded { get; set; }

        public FileTreePermission Permission { get; set; }
    }

    private sealed class SourceDirectoryNode(string name) : SourceNode(name)
    {
        public Dictionary<string, SourceNode> Children { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// Partial child knowledge used to resolve known descendants before the directory itself is
        /// fully loaded from the source.
        /// </summary>
        public Dictionary<string, PartialDirectoryEntry>? PartialChildren { get; set; }

        public static SourceDirectoryNode CreateRoot() => new(string.Empty);
    }

    private sealed class SourceFileNode(string name) : SourceNode(name)
    {
        public FileTreeContentHandle? Content { get; set; }
    }

    private readonly record struct PartialDirectoryEntry(string Name, bool IsDirectory);

    private static SourceNode CreateSourceNode(FileTreeSourceNode node) =>
        node switch
        {
            FileTreeSourceDirectory directory => new SourceDirectoryNode(directory.Name)
            {
                StatusChangedAt = directory.StatusChangedAt,
                ModifiedAt = directory.ModifiedAt,
                IsLoaded = true,
                Permission = directory.Permission
            },
            FileTreeSourceFile file => new SourceFileNode(file.Name)
            {
                StatusChangedAt = file.StatusChangedAt,
                ModifiedAt = file.ModifiedAt,
                IsLoaded = true,
                Content = file.Content,
                Permission = file.Permission
            },
            FileTreeSourceLazy { IsDirectory: true } lazy => new SourceDirectoryNode(lazy.Name)
            {
                StatusChangedAt = lazy.StatusChangedAt,
                ModifiedAt = lazy.ModifiedAt,
                IsLoaded = false,
                Permission = lazy.Permission
            },
            FileTreeSourceLazy lazy => new SourceFileNode(lazy.Name)
            {
                StatusChangedAt = lazy.StatusChangedAt,
                ModifiedAt = lazy.ModifiedAt,
                IsLoaded = false,
                Permission = lazy.Permission
            },
            _ => throw new InvalidOperationException("Unsupported source node type.")
        };

    private void AddSourcePathHint(string path, bool isFile)
    {
        PathUtilities.EnsureAbsolutePath(path);
        if (path == PathUtilities.RootPath)
        {
            return;
        }

        TryResolveOrCreateSourceParent(path, leafIsDirectory: !isFile, out _, out _);
    }

    private async ValueTask EnsureSourcePathLoadedAsync(
        string path,
        CancellationToken cancellationToken)
    {
        if (TryResolveLoadedSourceNode(path, out _))
        {
            return;
        }

        await LoadSourcePathsAsync([path], cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Loads source metadata for a batch through the same merge as individual lookups.</summary>
    private async ValueTask LoadSourcePathsAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        using var responseMemory = _memory.CreateScope();
        ApplySourceResponse(await _source.LoadAsync(paths, responseMemory, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Lets the source prepare its backing data before recursive traversal.</summary>
    internal async ValueTask PrepareRecursiveTraversalAsync(
        IReadOnlyList<string> paths,
        CancellationToken cancellationToken)
    {
        using var responseMemory = _memory.CreateScope();
        var response = await _source.PrepareRecursiveTraversalAsync(paths, responseMemory, cancellationToken).ConfigureAwait(false);
        ApplySourceResponse(response);
    }

    private async ValueTask<SourceNode?> ResolvePathAsync(
        string path,
        CancellationToken cancellationToken)
    {
        PathUtilities.EnsureAbsolutePath(path);
        cancellationToken.ThrowIfCancellationRequested();

        if (path == PathUtilities.RootPath)
        {
            await EnsureSourcePathLoadedAsync(path, cancellationToken).ConfigureAwait(false);
            return _sourceRootNode.IsLoaded ? _sourceRootNode : null;
        }

        if (!_sourceRootNode.IsLoaded && _sourceRootNode.PartialChildren == null)
        {
            await EnsureSourcePathLoadedAsync(PathUtilities.RootPath, cancellationToken).ConfigureAwait(false);
        }

        SourceNode current = _sourceRootNode;
        var currentPath = PathUtilities.RootPath;
        var segments = GetPathSegments(path);
        foreach (var segment in segments)
        {
            if (current is not SourceDirectoryNode directory)
            {
                return null;
            }

            currentPath = PathUtilities.CombinePath(currentPath, segment);
            var child = await ResolveSegmentAsync(directory, segment, currentPath, cancellationToken)
                .ConfigureAwait(false);
            if (child == null)
            {
                return null;
            }

            current = child;
        }

        return current;
    }

    private async ValueTask<SourceNode?> ResolveSegmentAsync(
        SourceDirectoryNode directory,
        string segment,
        string absolutePath,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (directory.Children.TryGetValue(segment, out var existing) && existing.IsLoaded)
        {
            return existing;
        }

        if (directory.PartialChildren is { } partialChildren
            && partialChildren.TryGetValue(segment, out var partial))
        {
            if (directory.Children.TryGetValue(segment, out var known))
            {
                return known;
            }

            SourceNode created = partial.IsDirectory
                ? new SourceDirectoryNode(partial.Name)
                : new SourceFileNode(partial.Name);
            created.Permission = FileTreePermission.Default;
            directory.Children[segment] = created;
            return created;
        }

        await EnsureSourcePathLoadedAsync(absolutePath, cancellationToken).ConfigureAwait(false);
        return directory.Children.GetValueOrDefault(segment);
    }

    private static List<string> GetPathSegments(string path)
    {
        var segments = new List<string>();
        var span = path.AsSpan();
        var index = 0;
        while (TryReadSegment(span, ref index, out var start, out var length, out _))
        {
            segments.Add(path.Substring(start, length));
        }

        return segments;
    }

    private bool TryResolveSourceNode(string path, out SourceNode? node)
    {
        node = ResolvePathAsync(path, CancellationToken.None).GetAwaiter().GetResult();
        return node != null;
    }

    private async ValueTask<SourceNode?> TryResolveSourceNodeAsync(
        string path,
        CancellationToken cancellationToken)
    {
        return await ResolvePathAsync(path, cancellationToken).ConfigureAwait(false);
    }

    private bool TryResolveSourceDirectory(string path, out SourceDirectoryNode? directory)
    {
        directory = null;
        if (!TryResolveSourceNode(path, out var node))
        {
            return false;
        }

        directory = node as SourceDirectoryNode;
        return directory != null;
    }

    private bool TryResolveSourceFile(string path, out SourceFileNode? file)
    {
        file = null;
        if (!TryResolveSourceNode(path, out var node))
        {
            return false;
        }

        file = node as SourceFileNode;
        return file != null;
    }

    private async ValueTask<SourceFileNode?> TryResolveSourceFileAsync(
        string path,
        CancellationToken cancellationToken)
    {
        var node = await TryResolveSourceNodeAsync(path, cancellationToken).ConfigureAwait(false);
        return node as SourceFileNode;
    }

    private async ValueTask<(bool Found, FileTreeContentHandle Content, DateTimeOffset ModifiedAt)> TryGetSourceFileContentAsync(
        string path,
        CancellationToken cancellationToken)
    {
        var (found, content, modifiedAt) = await TryGetSourceFileHandleAsync(path, cancellationToken).ConfigureAwait(false);
        return found
            ? (true, await MaterializeContentAsync(path, content, cancellationToken).ConfigureAwait(false), modifiedAt)
            : (false, default, default);
    }

    /// <summary>Resolves a file's source version independently of local edits, without retrieving its bytes.</summary>
    /// <remarks>
    /// Uses the source nodes already loaded by this tree, loading missing metadata when necessary.
    /// This is the content that removing the file's local delta reveals; it does not refresh loaded nodes.
    /// </remarks>
    public async ValueTask<(bool Found, FileTreeContentHandle Content, DateTimeOffset ModifiedAt)> TryGetSourceFileHandleAsync(
        string path,
        CancellationToken cancellationToken)
    {
        var file = await TryResolveSourceFileAsync(path, cancellationToken).ConfigureAwait(false);
        if (file == null)
            return (false, default, default);

        if (!file.IsLoaded)
        {
            await EnsureSourcePathLoadedAsync(path, cancellationToken).ConfigureAwait(false);
            file = await TryResolveSourceFileAsync(path, cancellationToken).ConfigureAwait(false);
        }

        return file?.Content is { } sourceContent
            ? (true, sourceContent, file.ModifiedAt)
            : (false, default, default);
    }

    private bool SourceNodeExists(string path, bool expectDirectory)
    {
        if (!TryResolveSourceNode(path, out var node) || node == null)
        {
            return false;
        }

        return expectDirectory ? node is SourceDirectoryNode : node is SourceFileNode;
    }

    private void ApplySourceResponse(FileTreeSourceResponse response)
    {
        foreach (var tree in response.Trees)
        {
            ApplySourceTree(tree);
        }
    }

    private void ApplySourceTree(FileTreeSourceTree tree)
    {
        PathUtilities.EnsureAbsolutePath(tree.AbsolutePath);

        if (tree.AbsolutePath == PathUtilities.RootPath)
        {
            if (tree.Root is not FileTreeSourceDirectory rootDirectory)
            {
                throw new InvalidOperationException("The source root must be a directory.");
            }

            _sourceMetadata.Grow(EstimateNewSourceMetadata(rootDirectory, _sourceRootNode, knownEntry: true));
            ApplySourceDirectory(_sourceRootNode, rootDirectory);
            return;
        }

        if (!TryResolveOrCreateSourceParent(tree.AbsolutePath, IsDirectoryNode(tree.Root), out var parent, out var leafName)
            || parent == null)
        {
            throw new InvalidOperationException($"Unable to apply source tree at '{tree.AbsolutePath}'.");
        }

        parent.Children.TryGetValue(leafName, out var previous);
        _sourceMetadata.Grow(EstimateNewSourceMetadata(tree.Root, previous, knownEntry: true));
        var applied = previous != null
            ? ApplyIntoExistingSourceNode(previous, tree.Root)
            : CreateAndApplySourceNode(tree.Root);
        parent.Children[leafName] = applied;
        parent.PartialChildren?.Remove(leafName);

        // Admit a loaded subtree before changing cached state. Re-advertised nodes and
        // path hints already own their allowance; repeated traversal does not charge again.
        static long EstimateNewSourceMetadata(FileTreeSourceNode source, SourceNode? existing, bool knownEntry)
        {
            var bytes = knownEntry ? 0 : EstimateEntryBytes(source.Name);
            if (source is FileTreeSourceDirectory directory)
            {
                var previous = existing as SourceDirectoryNode;
                foreach (var child in directory.Children)
                {
                    var cached = previous?.Children.GetValueOrDefault(child.Name);
                    bytes = checked(bytes + EstimateNewSourceMetadata(child, cached,
                        cached != null || previous?.PartialChildren?.ContainsKey(child.Name) == true));
                }
            }
            return bytes;
        }
    }

    /// <summary>Finds a loaded target even when its ancestors have only partial child knowledge.</summary>
    private bool TryResolveLoadedSourceNode(string path, out SourceNode? node)
    {
        if (TryResolveKnownSourceNode(path, out node) && node is { IsLoaded: true })
            return true;
        node = null;
        return false;
    }

    /// <summary>Reads cached metadata, including unloaded hints, without calling the source.</summary>
    private bool TryResolveKnownSourceNode(string path, out SourceNode? node)
    {
        node = null;
        if (path == PathUtilities.RootPath)
        {
            node = _sourceRootNode;
            return true;
        }

        var current = _sourceRootNode;
        var span = path.AsSpan();
        var index = 0;
        while (TryReadSegment(span, ref index, out var start, out var length, out var isLast))
        {
            var segment = path.Substring(start, length);
            if (!current.Children.TryGetValue(segment, out var child))
            {
                return false;
            }

            if (isLast)
            {
                node = child;
                return true;
            }

            if (child is not SourceDirectoryNode directory)
            {
                return false;
            }

            current = directory;
        }

        return false;
    }

    private bool TryResolveOrCreateSourceParent(
        string path,
        bool leafIsDirectory,
        out SourceDirectoryNode? parent,
        out string leafName)
    {
        parent = _sourceRootNode;
        leafName = string.Empty;

        var span = path.AsSpan();
        var index = 0;
        while (TryReadSegment(span, ref index, out var start, out var length, out var isLast))
        {
            var segment = path.Substring(start, length);
            if (isLast)
            {
                leafName = segment;
                if (!parent.Children.ContainsKey(segment) && parent.PartialChildren?.ContainsKey(segment) != true)
                    _sourceMetadata.Grow(EstimateEntryBytes(segment));
                parent.PartialChildren ??= new Dictionary<string, PartialDirectoryEntry>(StringComparer.Ordinal);
                parent.PartialChildren[segment] = new PartialDirectoryEntry(segment, leafIsDirectory);
                return true;
            }

            if (!parent.Children.TryGetValue(segment, out var child))
            {
                if (parent.PartialChildren?.ContainsKey(segment) != true)
                    _sourceMetadata.Grow(EstimateEntryBytes(segment));
                var created = new SourceDirectoryNode(segment)
                {
                    Permission = FileTreePermission.Default
                };
                parent.Children[segment] = created;
                parent.PartialChildren ??= new Dictionary<string, PartialDirectoryEntry>(StringComparer.Ordinal);
                parent.PartialChildren[segment] = new PartialDirectoryEntry(segment, true);
                parent = created;
                continue;
            }

            if (child is not SourceDirectoryNode directory)
            {
                return false;
            }

            parent.PartialChildren ??= new Dictionary<string, PartialDirectoryEntry>(StringComparer.Ordinal);
            parent.PartialChildren[segment] = new PartialDirectoryEntry(segment, true);

            parent = directory;
        }

        return false;
    }

    private static SourceNode CreateAndApplySourceNode(FileTreeSourceNode node)
    {
        var created = CreateSourceNode(node);
        switch (created)
        {
            case SourceDirectoryNode createdDirectory when node is FileTreeSourceDirectory sourceDirectory:
                ApplySourceDirectory(createdDirectory, sourceDirectory);
                break;
            case SourceFileNode createdFile when node is FileTreeSourceFile sourceFile:
                ApplySourceFile(createdFile, sourceFile);
                break;
        }

        return created;
    }

    private static SourceNode ApplyIntoExistingSourceNode(SourceNode existing, FileTreeSourceNode source)
    {
        return (existing, source) switch
        {
            (SourceDirectoryNode existingDirectory, FileTreeSourceDirectory sourceDirectory) =>
                ApplySourceDirectory(existingDirectory, sourceDirectory),
            (SourceFileNode existingFile, FileTreeSourceFile sourceFile) =>
                ApplySourceFile(existingFile, sourceFile),
            (SourceDirectoryNode existingDirectory, FileTreeSourceLazy lazy) when lazy.IsDirectory =>
                ApplySourceLazy(existingDirectory, lazy),
            (SourceFileNode existingFile, FileTreeSourceLazy lazy) when !lazy.IsDirectory =>
                ApplySourceLazy(existingFile, lazy),
            _ => CreateAndApplySourceNode(source)
        };
    }

    private static SourceDirectoryNode ApplySourceDirectory(
        SourceDirectoryNode target,
        FileTreeSourceDirectory source)
    {
        var existingChildren = new Dictionary<string, SourceNode>(target.Children, StringComparer.Ordinal);
        target.Children.Clear();
        target.StatusChangedAt = source.StatusChangedAt;
        target.ModifiedAt = source.ModifiedAt;
        target.Permission = source.Permission;
        target.IsLoaded = true;
        target.PartialChildren = null;

        foreach (var child in source.Children)
        {
            var applied = existingChildren.TryGetValue(child.Name, out var existing)
                ? ApplyIntoExistingSourceNode(existing, child)
                : CreateAndApplySourceNode(child);
            target.Children[child.Name] = applied;
        }

        return target;
    }

    private static SourceFileNode ApplySourceFile(
        SourceFileNode target,
        FileTreeSourceFile source)
    {
        target.StatusChangedAt = source.StatusChangedAt;
        target.ModifiedAt = source.ModifiedAt;
        // Keep a stored snapshot when the source re-advertises the same immutable reference.
        if (source.Content.Reference == null
            || !ReferenceEquals(target.Content?.Reference, source.Content.Reference))
            target.Content = source.Content;
        target.Permission = source.Permission;
        target.IsLoaded = true;
        return target;
    }

    private static TNode ApplySourceLazy<TNode>(
        TNode target,
        FileTreeSourceLazy source)
        where TNode : SourceNode
    {
        target.StatusChangedAt = source.StatusChangedAt;
        target.ModifiedAt = source.ModifiedAt;
        target.Permission = source.Permission;
        return target;
    }

    private static bool IsDirectoryNode(FileTreeSourceNode node) =>
        node switch
        {
            FileTreeSourceDirectory => true,
            FileTreeSourceFile => false,
            FileTreeSourceLazy lazy => lazy.IsDirectory,
            _ => throw new InvalidOperationException("Unsupported source node type.")
        };

}
