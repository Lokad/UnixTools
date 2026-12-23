using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tools;

internal enum SizeComparison { Exact, WhenKnownAtLookup }

internal static class FileChange
{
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
