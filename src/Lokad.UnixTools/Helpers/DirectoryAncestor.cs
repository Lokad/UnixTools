using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Helpers;

/// <summary>Track only the active branch so a sibling may revisit the same directory.</summary>
internal sealed class DirectoryAncestor(DirectoryAncestor? parent, FileIdentity? identity, int followedLinks)
{
    // A finite fallback for hosts that cannot supply stable directory identities.
    internal const int MaximumFollowedLinks = 40;

    private DirectoryAncestor? Parent { get; } = parent;
    private FileIdentity? Identity { get; } = identity;
    public int FollowedLinks { get; } = followedLinks;

    public bool Contains(FileIdentity candidate)
    {
        for (var entry = this; entry != null; entry = entry.Parent)
            if (entry.Identity == candidate)
                return true;
        return false;
    }

    public static DirectoryAncestor Root(FilePathInfo info) =>
        new(null, info.HasMetadata ? info.Metadata.Identity : null, 0);

    // Used by recursive searches when following links. Metadata from the parent
    // describes an ordinary directory but cannot identify a link's target.
    public async Task<FilePathResolutionResult> ResolveChildAsync(IShellHost host, ResolvedPath child,
        DirectoryEntry entry, FileMetadata? listed, FileSnapshotRequest snapshots, CancellationToken token)
    {
        if (entry.IsDirectory && listed.HasValue)
            return FilePathResolutionResult.Success(new FilePathInfo(FilePathKind.Directory, listed.Value));
        if (entry.Kind == FilePathKind.SymbolicLink && FollowedLinks >= MaximumFollowedLinks)
            return FilePathResolutionResult.Failure(new OperationError("Too many levels of symbolic links\n"));
        return (await host.ResolvePathsAsync([child.Lookup], FilePathInfoRequest.Metadata,
            snapshots, token).ConfigureAwait(false))[0];
    }

    public DirectoryAncestor? Descend(DirectoryEntry entry, FilePathInfo target)
    {
        var key = target.HasMetadata ? target.Metadata.Identity : null;
        return key != null && Contains(key) ? null
            : new DirectoryAncestor(this, key, FollowedLinks + (entry.Kind == FilePathKind.SymbolicLink ? 1 : 0));
    }
}
