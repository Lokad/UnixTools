using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tools;

internal enum SizeComparison { Exact, WhenKnownAtLookup }

internal static class FileChange
{
    // A rename can change timestamps, and a writer changes size and timestamps
    // itself. Only a host-supplied identity can track the object in these cases.
    internal static async ValueTask<OperationError?> VerifyIdentityAsync(IShellHost host,
        FilePathLookup path, FileIdentity? expected, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (expected == null)
            return null;
        var current = (await host.ResolvePathsAsync([path], FilePathInfoRequest.Metadata,
            FileSnapshotRequest.None, token).ConfigureAwait(false))[0];
        if (current.Error is { } error)
            return error;
        return current.Info.Kind == FilePathKind.File && current.Info.HasMetadata && current.Info.Metadata.Identity == expected
            ? null : new OperationError("File identity changed before operation\n");
    }

    internal static bool StillMatches(FilePathInfo current, FilePathKind kind, FileMetadata expected, SizeComparison size)
    {
        if (current.Kind != kind || !current.HasMetadata)
            return false;
        var actual = current.Metadata;
        return actual.Identity == expected.Identity && actual.ModifiedAt == expected.ModifiedAt &&
            actual.StatusChangedAt == expected.StatusChangedAt &&
            (actual.Size == expected.Size || size == SizeComparison.WhenKnownAtLookup && expected.Size == null);
    }
}
