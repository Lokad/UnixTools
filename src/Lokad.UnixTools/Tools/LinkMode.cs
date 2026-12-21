namespace Lokad.UnixTools.Tools;

/// <summary>Whether traversal dereferences symbolic links at operands and below directories.</summary>
internal enum LinkMode { Physical, FollowRootDirectories, FollowRoots, FollowAll }
