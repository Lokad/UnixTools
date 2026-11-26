using System;

namespace Lokad.UnixTools.Tree;

/// <summary>
/// Provides path helpers for file tree operations.
/// </summary>
public static class PathUtilities
{
    /// <summary> Gets the root path. </summary>
    public const string RootPath = "/";

    /// <summary>
    /// Combines a parent path with a child name.
    /// </summary>
    public static string CombinePath(string parent, string name) =>
        parent == "/" ? "/" + name : parent + "/" + name;

    /// <summary>
    /// Throws if the provided path is not absolute.
    /// </summary>
    public static void EnsureAbsolutePath(string path)
    {
        if (string.IsNullOrEmpty(path) || path[0] != '/')
            throw new InvalidOperationException("FileTree requires absolute paths.");
    }

    /// <summary>
    /// Tries to resolve the immediate child entry reached from an absolute directory path.
    /// </summary>
    /// <param name="directoryPath">Absolute directory path, including <see cref="RootPath"/>.</param>
    /// <param name="candidatePath">Absolute descendant file or directory path.</param>
    /// <param name="childName">Receives the immediate child name when the candidate belongs under the directory.</param>
    /// <param name="isDirectory">
    /// Receives whether the immediate child is a directory, inferred from the presence of further
    /// path segments after <paramref name="childName"/>.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when <paramref name="candidatePath"/> is directly under
    /// <paramref name="directoryPath"/> or inside one of its immediate child directories;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    public static bool TryGetImmediateChild(string directoryPath, string candidatePath, out string childName, out bool isDirectory)
    {
        EnsureAbsolutePath(directoryPath);
        EnsureAbsolutePath(candidatePath);

        childName = string.Empty;
        isDirectory = false;

        if (directoryPath != RootPath)
        {
            var prefix = directoryPath.EndsWith("/", StringComparison.Ordinal)
                ? directoryPath
                : directoryPath + "/";
            if (!candidatePath.StartsWith(prefix, StringComparison.Ordinal))
                return false;

            var remainder = candidatePath[prefix.Length..];
            var slash = remainder.IndexOf('/');
            if (slash < 0)
            {
                childName = remainder;
                return true;
            }

            childName = remainder[..slash];
            isDirectory = true;
            return true;
        }

        if (candidatePath.Length <= 1)
            return false;

        var remainderAtRoot = candidatePath[1..];
        var slashAtRoot = remainderAtRoot.IndexOf('/');
        if (slashAtRoot < 0)
        {
            childName = remainderAtRoot;
            return true;
        }

        childName = remainderAtRoot[..slashAtRoot];
        isDirectory = true;
        return true;
    }
}
