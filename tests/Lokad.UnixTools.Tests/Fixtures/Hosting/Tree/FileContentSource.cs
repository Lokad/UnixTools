using System;
using Lokad.ContentAddr;

namespace Lokad.UnixTools.Tree;

/// <summary>
/// Describes the source of file contents used in a <see cref="TreeDiff"/>.
/// </summary>
/// <remarks>
/// When <see cref="Kind"/> is <see cref="FileContentSourceKind.InitialPath"/>, any inline or blob
/// payloads represent cached content that must match the data at <see cref="InitialPath"/>.
/// Inline content is considered present only when <see cref="HasInlineContent"/> is true, even
/// if it is empty.
/// </remarks>
public readonly struct FileContentSource
{
    private FileContentSource(
        FileContentSourceKind kind,
        ReadOnlyMemory<byte> inlineContent,
        string initialPath,
        IReadBlobRef? blob,
        bool hasInlineContent,
        long contentSize)
    {
        if (contentSize is < 0)
            throw new ArgumentOutOfRangeException(nameof(contentSize), "File size must be non-negative.");
        if (kind == FileContentSourceKind.Blob && blob == null)
            throw new ArgumentNullException(nameof(blob), "Blob content source requires a blob reference.");
        if (kind == FileContentSourceKind.Blob && inlineContent.Length != 0)
            throw new ArgumentException("Blob content source cannot include inline content.", nameof(inlineContent));
        if (kind == FileContentSourceKind.Blob && !string.IsNullOrEmpty(initialPath))
            throw new ArgumentException("Blob content source cannot include an initial path.", nameof(initialPath));
        if (!hasInlineContent && inlineContent.Length != 0)
            throw new ArgumentException("Inline content must be explicitly marked as present.", nameof(inlineContent));
        if (kind == FileContentSourceKind.Inline && !hasInlineContent)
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
    public static FileContentSource None => new(
        FileContentSourceKind.None,
        ReadOnlyMemory<byte>.Empty,
        string.Empty,
        null,
        hasInlineContent: false,
        contentSize: 0);

    /// <summary>
    /// Gets the content source kind.
    /// </summary>
    public FileContentSourceKind Kind { get; }

    /// <summary>
    /// Gets the inline content bytes for <see cref="FileContentSourceKind.Inline"/>.
    /// </summary>
    public ReadOnlyMemory<byte> InlineContent { get; }

    /// <summary>
    /// Gets the content-addressable blob containing the file data, when available.
    /// </summary>
    public IReadBlobRef? Blob { get; }

    /// <summary>
    /// Gets the absolute path of the source file for <see cref="FileContentSourceKind.InitialPath"/>.
    /// </summary>
    public string InitialPath { get; }

    /// <summary>
    /// Gets a value indicating whether inline content is present, even when empty.
    /// </summary>
    public bool HasInlineContent { get; }

    /// <summary>
    /// Gets the byte size carried by this content source.
    /// </summary>
    public long ContentSize { get; }

    /// <summary>
    /// Creates a content source from inline bytes.
    /// </summary>
    public static FileContentSource FromInline(ReadOnlyMemory<byte> content, IReadBlobRef? blob = null) =>
        new(FileContentSourceKind.Inline, content, string.Empty, blob, hasInlineContent: true, contentSize: content.Length);

    /// <summary>
    /// Creates a content source that references the initial file at the provided path.
    /// </summary>
    public static FileContentSource FromInitialPath(string path, long contentSize, IReadBlobRef? blob = null) =>
        new(FileContentSourceKind.InitialPath, ReadOnlyMemory<byte>.Empty, path, blob, hasInlineContent: false, contentSize);

    /// <summary>
    /// Creates a content source that references the initial file and carries an inline cached copy.
    /// </summary>
    public static FileContentSource FromInitialPathWithInline(
        string path,
        ReadOnlyMemory<byte> inlineContent,
        IReadBlobRef? blob = null) =>
        new(FileContentSourceKind.InitialPath, inlineContent, path, blob, hasInlineContent: true, contentSize: inlineContent.Length);

    /// <summary>
    /// Creates a content source that references a content-addressable blob.
    /// </summary>
    public static FileContentSource FromBlob(IReadBlobRef blob, long contentSize) =>
        new(FileContentSourceKind.Blob, ReadOnlyMemory<byte>.Empty, string.Empty, blob, hasInlineContent: false, contentSize);
}
