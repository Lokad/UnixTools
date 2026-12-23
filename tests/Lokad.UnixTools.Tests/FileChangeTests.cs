using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class FileChangeTests
{
    [Theory]
    [InlineData(null, null, true, true)]
    [InlineData(null, 5L, false, true)]
    [InlineData(5L, null, false, false)]
    [InlineData(5L, 6L, false, false)]
    [InlineData(5L, 5L, true, true)]
    public void ConfirmationAndReplacementCompareKnownSizes(long? before, long? after, bool exact, bool whenKnown)
    {
        var current = new FilePathInfo(FilePathKind.File, Metadata(after));
        var previous = Metadata(before);
        Assert.Equal(exact, FileChange.StillMatches(current, FilePathKind.File, previous, SizeComparison.Exact));
        Assert.Equal(whenKnown, FileChange.StillMatches(current, FilePathKind.File, previous, SizeComparison.WhenKnownAtLookup));
        Assert.False(FileChange.StillMatches(current, FilePathKind.Directory, previous, SizeComparison.Exact));
        Assert.False(FileChange.StillMatches(FilePathInfo.FromKind(FilePathKind.File), FilePathKind.File,
            previous, SizeComparison.WhenKnownAtLookup));

        static FileMetadata Metadata(long? size) =>
            new(size, DateTimeOffset.UnixEpoch, FileAccessRights.Read, null, null, null, null, null);
    }
}
