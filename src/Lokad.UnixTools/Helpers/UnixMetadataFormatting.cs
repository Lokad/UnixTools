using System;
using System.Globalization;

using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Helpers;

/// <summary>Selects a deterministic Unix-style timestamp representation.</summary>
internal enum UnixTimestampStyle
{
    /// <summary>Includes the complete date, time, and numeric offset.</summary>
    Detailed,

    /// <summary>Uses the stable non-recent layout used by metadata listings.</summary>
    StableListing
}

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

    public static string FormatTimestamp(DateTimeOffset value, UnixTimestampStyle style) =>
        value.ToString(GetTimestampFormat(style), CultureInfo.InvariantCulture);

    public static string GetTimestampFormat(UnixTimestampStyle style) =>
        style switch
        {
            UnixTimestampStyle.Detailed => "yyyy-MM-dd HH:mm:ss zzz",
            UnixTimestampStyle.StableListing => "MMM dd  yyyy",
            _ => throw new ArgumentOutOfRangeException(nameof(style), style, "Unknown Unix timestamp style.")
        };
}
