using System;
using Lokad.ContentAddr;

namespace Lokad.UnixTools.Tree;

/// <summary>
/// Describes the content source used when re-applying diffs to a different initial tree.
/// </summary>
/// <remarks>
/// When <see cref="Kind"/> is <see cref="DiffContentSourceKind.InitialPath"/>, the source path
/// is authoritative but may be accompanied by fallback content in <see cref="InlineContent"/>
/// or <see cref="Blob"/>. Fallback content is used only when the source path is missing; if the
/// source path exists, the content is refreshed from the target tree to preserve invariants.
/// Inline content is considered present only when <see cref="HasInlineContent"/> is true, even
/// if it is empty.
/// </remarks>
public readonly struct DiffContentSource
{
    private DiffContentSource(
        DiffContentSourceKind kind,
        ReadOnlyMemory<byte> inlineContent,
        string initialPath,
        IReadBlobRef? blob,
        bool hasInlineContent,
        long contentSize)
    {
        if (contentSize is < 0)
            throw new ArgumentOutOfRangeException(nameof(contentSize), "File size must be non-negative.");
        if (kind == DiffContentSourceKind.Blob && blob == null)
            throw new ArgumentNullException(nameof(blob), "Blob content source requires a blob reference.");
        if (kind == DiffContentSourceKind.Blob && inlineContent.Length != 0)
            throw new ArgumentException("Blob content source cannot include inline content.", nameof(inlineContent));
        if (kind == DiffContentSourceKind.Blob && !string.IsNullOrEmpty(initialPath))
            throw new ArgumentException("Blob content source cannot include an initial path.", nameof(initialPath));
        if (!hasInlineContent && inlineContent.Length != 0)
            throw new ArgumentException("Inline content must be explicitly marked as present.", nameof(inlineContent));
        if (kind == DiffContentSourceKind.Inline && !hasInlineContent)
            throw new ArgumentException("Inline content must be present for inline sources.", nameof(inlineContent));

        Kind = kind;
        InlineContent = inlineContent;
        InitialPath = initialPath;
        Blob = blob;
        HasInlineContent = hasInlineContent;
        ContentSize = hasInlineContent ? inlineContent.Length : contentSize;
    }

    /// <summary>
    /// Gets a content source that represents no file data.
    /// </summary>
    public static DiffContentSource None => new(
        DiffContentSourceKind.None,
        ReadOnlyMemory<byte>.Empty,
        string.Empty,
        null,
        hasInlineContent: false,
        contentSize: 0);

    /// <summary>
    /// Gets the content source kind.
    /// </summary>
    public DiffContentSourceKind Kind { get; }

    /// <summary>
    /// Gets the inline content bytes for <see cref="DiffContentSourceKind.Inline"/>.
    /// </summary>
    public ReadOnlyMemory<byte> InlineContent { get; }

    /// <summary>
    /// Gets the content-addressable blob containing the file data, when available.
    /// </summary>
    public IReadBlobRef? Blob { get; }

    /// <summary>
    /// Gets the absolute path of the source file for <see cref="DiffContentSourceKind.InitialPath"/>.
    /// </summary>
    public string InitialPath { get; }

    /// <summary>
    /// Gets a value indicating whether inline content is present, even when empty.
    /// </summary>
    public bool HasInlineContent { get; }

    /// <summary>
    /// Gets the byte size carried by the content source.
    /// </summary>
    public long ContentSize { get; }

    /// <summary>
    /// Creates a content source from inline bytes.
    /// </summary>
    public static DiffContentSource FromInline(ReadOnlyMemory<byte> content, IReadBlobRef? blob = null) =>
        new(DiffContentSourceKind.Inline, content, string.Empty, blob, hasInlineContent: true, contentSize: content.Length);

    /// <summary>
    /// Creates a content source that references the initial file at the provided path.
    /// </summary>
    public static DiffContentSource FromInitialPath(string path, long contentSize) =>
        new(DiffContentSourceKind.InitialPath, ReadOnlyMemory<byte>.Empty, path, null, hasInlineContent: false, contentSize);

    /// <summary>
    /// Creates a content source that references the initial file with blob fallback content.
    /// </summary>
    public static DiffContentSource FromInitialPath(string path, IReadBlobRef blob, long contentSize) =>
        new(DiffContentSourceKind.InitialPath, ReadOnlyMemory<byte>.Empty, path, blob, hasInlineContent: false, contentSize);

    /// <summary>
    /// Creates a content source that references the initial file and carries inline fallback content.
    /// </summary>
    public static DiffContentSource FromInitialPathWithInline(
        string path,
        ReadOnlyMemory<byte> inlineContent,
        IReadBlobRef? blob = null) =>
        new(DiffContentSourceKind.InitialPath, inlineContent, path, blob, hasInlineContent: true, contentSize: inlineContent.Length);

    /// <summary>
    /// Creates a content source that references a content-addressable blob.
    /// </summary>
    public static DiffContentSource FromBlob(IReadBlobRef blob, long contentSize) =>
        new(DiffContentSourceKind.Blob, ReadOnlyMemory<byte>.Empty, string.Empty, blob, hasInlineContent: false, contentSize);
}
