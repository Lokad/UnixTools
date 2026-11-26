using Lokad.UnixTools.Hosting;
namespace Lokad.UnixTools.Tree;

/// <summary>
/// Represents a single change used when re-applying diffs.
/// </summary>
public readonly struct DiffTreeChange
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DiffTreeChange"/> struct.
    /// </summary>
    /// <param name="kind">The change kind.</param>
    /// <param name="path">The absolute path to the changed node.</param>
    public DiffTreeChange(TreeChangeKind kind, ShellPath path)
        : this(kind, path, DiffContentSource.None)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DiffTreeChange"/> struct.
    /// </summary>
    /// <param name="kind">The change kind.</param>
    /// <param name="path">The absolute path to the changed node.</param>
    /// <param name="contentSource">The diff content source for created or modified files.</param>
    public DiffTreeChange(
        TreeChangeKind kind,
        ShellPath path,
        DiffContentSource contentSource)
    {
        Kind = kind;
        Path = path;
        ContentSource = contentSource;
    }

    /// <summary>
    /// Gets the change kind.
    /// </summary>
    public TreeChangeKind Kind { get; }

    /// <summary>
    /// Gets the absolute path to the changed node.
    /// </summary>
    public ShellPath Path { get; }

    /// <summary>
    /// Gets the content source for created or modified files.
    /// </summary>
    public DiffContentSource ContentSource { get; }
}
