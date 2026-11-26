using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Lokad.ContentAddr;

namespace Lokad.UnixTools.Tree;

/// <summary>
/// Builds static <see cref="FileTreeSourceResponse"/> instances from absolute paths.
/// </summary>
public sealed class TreeSourceBuilder
{
    private readonly MutableDirectory _root = new(string.Empty, DateTimeOffset.UnixEpoch);

    public void AddDirectory(string path) => AddDirectory(path, DateTimeOffset.UnixEpoch);

    public void AddDirectory(string path, DateTimeOffset modifiedAt)
    {
        EnsureAbsolute(path);
        var parts = SplitPath(path);
        var current = _root;
        foreach (var part in parts)
        {
            if (!current.Children.TryGetValue(part, out var child))
            {
                var created = new MutableDirectory(part, modifiedAt);
                current.Children.Add(part, created);
                current = created;
                continue;
            }

            if (child is not MutableDirectory folder)
                throw new InvalidOperationException("Cannot create directory over a file.");

            current = folder;
        }
    }

    public void AddFile(string path, string content) =>
        AddFile(path, Encoding.UTF8.GetBytes(content), DateTimeOffset.UnixEpoch);

    public void AddFile(string path, string content, DateTimeOffset modifiedAt) =>
        AddFile(path, Encoding.UTF8.GetBytes(content), modifiedAt);

    public void AddFile(
        string path,
        byte[] content,
        DateTimeOffset? modifiedAt = null,
        IReadBlobRef? blob = null) =>
        AddFile(path, new FileTreeContentHandle(content.LongLength, content, blob),
            modifiedAt ?? DateTimeOffset.UnixEpoch, FileTreePermission.Default);

    /// <summary>Adds a file whose content is already stored as a blob.</summary>
    public void AddBlobFile(string path, long size, IReadBlobRef blob) =>
        AddBlobFile(path, size, blob, FileTreePermission.Default);

    /// <summary>Adds a blob-backed file with the specified permission.</summary>
    public void AddBlobFile(string path, long size, IReadBlobRef blob, FileTreePermission permission) =>
        AddFile(path, new FileTreeContentHandle(size, inMemory: null, blob), DateTimeOffset.UnixEpoch, permission);

    public FileTreeSourceResponse BuildResponse()
    {
        var rootChildren = _root.Children.Values.Select(BuildNode).ToArray();
        var rootModifiedAt = rootChildren.Length == 0
            ? _root.ModifiedAt
            : rootChildren.Max(c => c.ModifiedAt);
        return TreeSource.Response(rootModifiedAt, rootChildren);
    }

    public IFileTreeSource BuildSource() => TreeSource.Source(BuildResponse());

    private void AddFile(
        string path,
        FileTreeContentHandle content,
        DateTimeOffset modifiedAt,
        FileTreePermission permission)
    {
        EnsureAbsolute(path);
        var parts = SplitPath(path);
        if (parts.Count == 0)
            throw new InvalidOperationException("File path must contain a name.");

        var current = _root;
        for (var i = 0; i < parts.Count - 1; i++)
        {
            var part = parts[i];
            if (!current.Children.TryGetValue(part, out var child))
            {
                var created = new MutableDirectory(part, modifiedAt);
                current.Children.Add(part, created);
                current = created;
                continue;
            }

            if (child is not MutableDirectory folder)
                throw new InvalidOperationException("Cannot create file under a file.");

            current = folder;
        }

        current.Children[parts[^1]] = new MutableFile(parts[^1], content, modifiedAt, permission);
    }

    private static FileTreeSourceNode BuildNode(MutableNode node) =>
        node switch
        {
            MutableDirectory directory => new FileTreeSourceDirectory(
                directory.Name,
                null,
                directory.ModifiedAt,
                directory.Children.Values.Select(BuildNode).ToArray()),
            MutableFile file => new FileTreeSourceFile(file.Name, null, file.ModifiedAt, file.Content, file.Permission),
            _ => throw new InvalidOperationException("Unsupported mutable node.")
        };

    private static IReadOnlyList<string> SplitPath(string path)
    {
        var trimmed = path.Trim();
        if (trimmed == "/")
            return [];

        return trimmed.TrimStart('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
    }

    private static void EnsureAbsolute(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path[0] != '/')
            throw new InvalidOperationException("Paths must be absolute.");
    }

    private abstract class MutableNode(string name, DateTimeOffset modifiedAt)
    {
        public string Name { get; } = name;
        public DateTimeOffset ModifiedAt { get; } = modifiedAt;
    }

    private sealed class MutableDirectory(string name, DateTimeOffset modifiedAt) : MutableNode(name, modifiedAt)
    {
        public Dictionary<string, MutableNode> Children { get; } = new(StringComparer.Ordinal);
    }

    private sealed class MutableFile(
        string name,
        FileTreeContentHandle content,
        DateTimeOffset modifiedAt,
        FileTreePermission permission) : MutableNode(name, modifiedAt)
    {
        public FileTreeContentHandle Content { get; } = content;
        public FileTreePermission Permission { get; } = permission;
    }
}
