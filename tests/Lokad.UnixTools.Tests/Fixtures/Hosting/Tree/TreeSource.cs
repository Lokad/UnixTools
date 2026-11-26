using System;
using System.Linq;
using Lokad.ContentAddr;

namespace Lokad.UnixTools.Tree;

/// <summary>
/// Helpers for building static tree-source responses in tests and callers.
/// </summary>
public static class TreeSource
{
    public static FileTreeSourceFile File(
        string name,
        string content,
        DateTimeOffset? modifiedAt = null,
        IReadBlobRef? blob = null) =>
        File(name, System.Text.Encoding.UTF8.GetBytes(content), modifiedAt, blob);

    public static FileTreeSourceFile File(
        string name,
        string content,
        DateTimeOffset? modifiedAt,
        IReadBlobRef? blob,
        FileTreePermission permission) =>
        File(name, System.Text.Encoding.UTF8.GetBytes(content), modifiedAt, blob, permission);

    public static FileTreeSourceFile File(
        string name,
        byte[] content,
        DateTimeOffset? modifiedAt = null,
        IReadBlobRef? blob = null)
        => File(name, content, modifiedAt, blob, FileTreePermission.Default);

    public static FileTreeSourceFile File(
        string name,
        byte[] content,
        DateTimeOffset? modifiedAt,
        IReadBlobRef? blob,
        FileTreePermission permission)
    {
        var timestamp = modifiedAt ?? DateTimeOffset.UnixEpoch;
        return new FileTreeSourceFile(
            name,
            null,
            timestamp,
            new FileTreeContentHandle(content.LongLength, content, blob),
            permission);
    }

    public static FileTreeSourceFile BlobFile(
        string name,
        long size,
        IReadBlobRef blob,
        DateTimeOffset? modifiedAt = null)
        => BlobFile(name, size, blob, modifiedAt, FileTreePermission.Default);

    public static FileTreeSourceFile BlobFile(
        string name,
        long size,
        IReadBlobRef blob,
        DateTimeOffset? modifiedAt,
        FileTreePermission permission)
    {
        var timestamp = modifiedAt ?? DateTimeOffset.UnixEpoch;
        return new FileTreeSourceFile(
            name,
            null,
            timestamp,
            new FileTreeContentHandle(size, inMemory: null, blob),
            permission);
    }

    public static FileTreeSourceDirectory Directory(
        string name,
        params FileTreeSourceNode[] children)
    {
        var modifiedAt = children.Length == 0
            ? DateTimeOffset.UnixEpoch
            : children.Max(c => c.ModifiedAt);
        return Directory(name, modifiedAt, children);
    }

    public static FileTreeSourceDirectory Directory(
        string name,
        FileTreePermission permission,
        params FileTreeSourceNode[] children)
    {
        var modifiedAt = children.Length == 0
            ? DateTimeOffset.UnixEpoch
            : children.Max(c => c.ModifiedAt);
        return Directory(name, modifiedAt, permission, children);
    }

    public static FileTreeSourceDirectory Directory(
        string name,
        DateTimeOffset modifiedAt,
        params FileTreeSourceNode[] children) =>
        new(name, null, modifiedAt, children, FileTreePermission.Default);

    public static FileTreeSourceDirectory Directory(
        string name,
        DateTimeOffset modifiedAt,
        FileTreePermission permission,
        params FileTreeSourceNode[] children) =>
        new(name, null, modifiedAt, children, permission);

    public static FileTreeSourceResponse Response(params FileTreeSourceNode[] rootChildren)
    {
        var rootModifiedAt = rootChildren.Length == 0
            ? DateTimeOffset.UnixEpoch
            : rootChildren.Max(c => c.ModifiedAt);
        return Response(rootModifiedAt, rootChildren);
    }

    public static FileTreeSourceResponse Response(
        DateTimeOffset rootModifiedAt,
        params FileTreeSourceNode[] rootChildren) =>
        new([
            new FileTreeSourceTree(
                PathUtilities.RootPath,
                new FileTreeSourceDirectory(string.Empty, null, rootModifiedAt, rootChildren))
        ]);

    public static IFileTreeSource Source(FileTreeSourceResponse response) =>
        new StaticFileTreeSource(response);

    public static IFileTreeSource Source(params FileTreeSourceNode[] rootChildren) =>
        Source(Response(rootChildren));

    public static IFileTreeSource Empty() => Source(Response());
}
