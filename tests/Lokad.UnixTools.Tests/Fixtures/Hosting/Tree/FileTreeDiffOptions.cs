namespace Lokad.UnixTools.Tree;

/// <summary>
/// Options that control diff extraction from <see cref="FileTree"/>.
/// </summary>
public readonly struct FileTreeDiffOptions
{
    /// <summary>
    /// Initializes a new instance of the <see cref="FileTreeDiffOptions"/> struct.
    /// </summary>
    /// <param name="forceContentToBlob">True to force diff content to blob-backed sources.</param>
    public FileTreeDiffOptions(bool forceContentToBlob)
    {
        ForceContentToBlob = forceContentToBlob;
    }

    /// <summary>
    /// Gets a value indicating whether diff content must be forced to blobs.
    /// </summary>
    public bool ForceContentToBlob { get; }

    /// <summary>
    /// Gets default diff options.
    /// </summary>
    public static FileTreeDiffOptions Default => new(false);

    /// <summary>
    /// Gets diff options that force content to blob-backed sources.
    /// </summary>
    public static FileTreeDiffOptions ForceBlobContent => new(true);
}
