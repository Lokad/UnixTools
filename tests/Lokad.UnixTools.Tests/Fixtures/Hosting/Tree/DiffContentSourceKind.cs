namespace Lokad.UnixTools.Tree;

/// <summary>
/// Enumerates available content sources when re-applying diffs.
/// </summary>
public enum DiffContentSourceKind
{
    /// <summary>
    /// No content source applies.
    /// </summary>
    None,

    /// <summary>
    /// The content is provided inline as bytes.
    /// </summary>
    Inline,

    /// <summary>
    /// The content is sourced from an immutable initial file path.
    /// </summary>
    InitialPath,

    /// <summary>
    /// The content is sourced from a content-addressable blob.
    /// </summary>
    Blob
}
