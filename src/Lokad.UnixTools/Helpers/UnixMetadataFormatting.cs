using System;
using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Helpers;

namespace Lokad.UnixTools.Helpers;

/// <summary>Provides shared invariant metadata values and timestamp formatting.</summary>
internal static class UnixMetadataFormatting
{
    public const string OwnerName = "lokad";
    public const string GroupName = "lokad";

    public static string DescribeKind(FilePathKind kind) => kind switch
    {
        FilePathKind.Directory => "directory",
        FilePathKind.File => "regular file",
        FilePathKind.SymbolicLink => "symbolic link",
        FilePathKind.BlockDevice => "block special file",
        FilePathKind.CharacterDevice => "character special file",
        FilePathKind.Fifo => "fifo",
        FilePathKind.Socket => "socket",
        _ => "special file"
    };

    public const string StableListingFormat = "MMM dd  yyyy";

    public static string FormatStatTimestamp(DateTimeOffset value) =>
        GnuDateFormatting.Format(value, "%F %T.%N %z");
}
