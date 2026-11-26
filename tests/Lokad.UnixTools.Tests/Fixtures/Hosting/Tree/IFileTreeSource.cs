using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Lokad.ContentAddr;

namespace Lokad.UnixTools.Tree;

/// <summary>
/// Retrieves loaded source-node contents for a <see cref="FileTree"/>.
/// </summary>
/// <remarks>
/// Implementations may batch or over-fetch internally. The response must include all requested
/// absolute paths and may include additional descendants or related ancestors when that is cheaper
/// for the underlying store. Returned roots must be ordered so that ancestors appear before
/// descendants, which allows the tree to apply them in a single pass.
///
/// Calls on a given source instance are serialized by the caller. Implementations may therefore
/// keep mutable per-instance caches without additional synchronization. Opens on returned
/// <see cref="FileContentReference"/> instances are independent of these calls and may overlap.
/// </remarks>
public interface IFileTreeSource
{
    /// <summary>
    /// Loads the source contents for one or more absolute paths.
    /// </summary>
    /// <param name="paths">Absolute POSIX paths to load.</param>
    /// <param name="responseMemory">Caller-owned allowance kept alive until the response is consumed.
    /// Admit retained copies under their destination owner before releasing this allowance.
    /// Source caches use their own longer-lived budget.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    ValueTask<FileTreeSourceResponse> LoadAsync(
        IReadOnlyList<string> paths,
        Lokad.UnixTools.Hosting.Memory.IMemoryBudget responseMemory,
        CancellationToken cancellationToken);

    /// <summary>
    /// Prepares latency-sensitive backing data before an unbounded recursive traversal.
    /// </summary>
    /// <remarks>
    /// Returned trees follow the same rules as <see cref="LoadAsync"/> and are applied before
    /// ordinary traversal begins. Sources without specialized preparation may delegate to
    /// <see cref="LoadAsync"/>.
    /// </remarks>
    /// <param name="paths">Absolute POSIX roots that are about to be traversed recursively.</param>
    /// <param name="responseMemory">Caller-owned allowance kept alive until the response is consumed.
    /// Admit retained copies under their destination owner before releasing this allowance.
    /// Source caches use their own longer-lived budget.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    ValueTask<FileTreeSourceResponse> PrepareRecursiveTraversalAsync(
        IReadOnlyList<string> paths,
        Lokad.UnixTools.Hosting.Memory.IMemoryBudget responseMemory,
        CancellationToken cancellationToken);
}

/// <summary>
/// Represents a batch of source nodes returned by <see cref="IFileTreeSource"/>.
/// </summary>
/// <param name="Trees">
/// A forest of loaded subtrees. Every requested path must appear exactly once as either a root in
/// this forest or inside one of its roots. Roots must be ordered so that ancestors precede
/// descendants.
/// </param>
public readonly record struct FileTreeSourceResponse(IReadOnlyList<FileTreeSourceTree> Trees);

/// <summary>
/// Represents one loaded subtree rooted at an absolute path.
/// </summary>
/// <param name="AbsolutePath">The absolute POSIX path of the subtree root.</param>
/// <param name="Root">The loaded node at <paramref name="AbsolutePath"/>.</param>
public readonly record struct FileTreeSourceTree(string AbsolutePath, FileTreeSourceNode Root);

/// <summary>
/// Base type for nodes returned by <see cref="IFileTreeSource"/>.
/// </summary>
/// <remarks>
/// The returned node graph is tree-shaped: children are addressed by name relative to their
/// containing directory, while the enclosing <see cref="FileTreeSourceTree"/> supplies the
/// absolute path for the root.
/// StatusChangedAt is the last status/path change time, or null when unknown; ModifiedAt does not establish it.
/// </remarks>
public abstract record FileTreeSourceNode(
    string Name,
    DateTimeOffset? StatusChangedAt,
    DateTimeOffset ModifiedAt,
    FileTreePermission Permission = FileTreePermission.Default);

/// <summary>
/// Represents a loaded file node from the source tree.
/// </summary>
public sealed record FileTreeSourceFile(
    string Name,
    DateTimeOffset? StatusChangedAt,
    DateTimeOffset ModifiedAt,
    FileTreeContentHandle Content,
    FileTreePermission Permission = FileTreePermission.Default)
    : FileTreeSourceNode(Name, StatusChangedAt, ModifiedAt, Permission);

/// <summary>
/// Represents a loaded directory node from the source tree.
/// </summary>
/// <remarks>
/// The directory is fully loaded: <see cref="Children"/> is the complete child set known by the
/// source for that directory at fetch time.
/// </remarks>
public sealed record FileTreeSourceDirectory(
    string Name,
    DateTimeOffset? StatusChangedAt,
    DateTimeOffset ModifiedAt,
    IReadOnlyList<FileTreeSourceNode> Children,
    FileTreePermission Permission = FileTreePermission.Default)
    : FileTreeSourceNode(Name, StatusChangedAt, ModifiedAt, Permission);

/// <summary>
/// Represents a known source node whose existence and kind are known, but whose content is not.
/// </summary>
/// <remarks>
/// Lazy nodes let a source advertise a child entry in a parent directory without forcing the
/// source to load the child's own contents immediately. A later direct load of that path is
/// expected to replace this node with a concrete file or directory payload.
/// </remarks>
public sealed record FileTreeSourceLazy(
    string Name,
    bool IsDirectory,
    DateTimeOffset? StatusChangedAt,
    DateTimeOffset ModifiedAt,
    FileTreePermission Permission = FileTreePermission.Default)
    : FileTreeSourceNode(Name, StatusChangedAt, ModifiedAt, Permission);

/// <summary>
/// Describes file contents returned by <see cref="IFileTreeSource"/>.
/// </summary>
/// <remarks>
/// A handle contains inline bytes, a blob, or a version-bound reference. All representations
/// present must describe the same bytes. Inline content length must equal <see cref="Size"/>.
/// </remarks>
public readonly partial struct FileTreeContentHandle
{
    /// <summary>
    /// Initializes a new instance of the <see cref="FileTreeContentHandle"/> struct.
    /// </summary>
    public FileTreeContentHandle(long size, ReadOnlyMemory<byte>? inMemory, IReadBlobRef? blob)
    {
        if (size < 0)
            throw new ArgumentOutOfRangeException(nameof(size), "File size must be non-negative.");
        if (inMemory is null && blob is null)
            throw new ArgumentException("A file handle must provide inline content, a blob, or both.");
        if (inMemory is { Length: var length } && length != size)
            throw new ArgumentException("Inline content length must match the declared file size.", nameof(inMemory));

        Size = size;
        InMemory = inMemory;
        Blob = blob;
    }

    private FileTreeContentHandle(FileContentReference reference)
    {
        Size = reference.Size;
        Reference = reference;
    }

    /// <summary>Captures an immutable version without retrieving its bytes.</summary>
    public static FileTreeContentHandle FromReference(FileContentReference reference) => new(reference);

    private FileTreeContentHandle(FileTreeContentHandle original, IReadBlobRef blob, long size)
        : this(size, inMemory: null, blob)
    {
        Reference = original.Reference;
    }

    internal FileTreeContentHandle WithBlob(IReadBlobRef blob, long size) => new(this, blob, size);

    /// <summary>
    /// Gets the exact byte size, or null when the reference does not supply it.
    /// </summary>
    public long? Size { get; }

    /// <summary>The immutable provider version, when supplied by the source.</summary>
    public FileContentReference? Reference { get; }

    /// <summary>
    /// Gets the inline file bytes when available.
    /// </summary>
    public ReadOnlyMemory<byte>? InMemory { get; }

    /// <summary>
    /// Gets the content-addressable blob reference when available.
    /// </summary>
    public IReadBlobRef? Blob { get; }

    /// <summary>
    /// Gets a value indicating whether inline bytes are present.
    /// </summary>
    public bool HasInMemory => InMemory is not null;

    /// <summary>
    /// Gets a value indicating whether a blob reference is present.
    /// </summary>
    public bool HasBlob => Blob is not null;
}
