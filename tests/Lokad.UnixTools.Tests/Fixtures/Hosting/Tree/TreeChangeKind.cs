namespace Lokad.UnixTools.Tree;

/// <summary>
/// Describes the kind of change captured in a <see cref="TreeDiff"/>.
/// </summary>
public enum TreeChangeKind
{
    /// <summary>
    /// A file was created.
    /// </summary>
    FileCreated,

    /// <summary>
    /// A file was modified.
    /// </summary>
    FileModified,

    /// <summary>
    /// A file was deleted.
    /// </summary>
    FileDeleted,

    /// <summary>
    /// A directory was created.
    /// </summary>
    DirectoryCreated,

    /// <summary>
    /// A directory was deleted.
    /// </summary>
    DirectoryDeleted,

    /// <summary>A directory replaces the previous entry and its entire subtree.</summary>
    DirectoryReplaced
}
