namespace Lokad.UnixTools.Tree;

/// <summary>
/// Declares a tree or node's write policy; Default inherits the tree's configured policy.
/// </summary>
public enum FileTreePermission
{
    Default,
    ReadOnly,
    ReadWrite
}
