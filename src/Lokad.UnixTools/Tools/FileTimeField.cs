using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tools;

internal enum FileTimeField { Modified, Accessed, Changed }

internal static class FileTimeFields
{
    internal static DateTimeOffset? Select(this FileTimeField field, in FileMetadata metadata) => field switch
    {
        FileTimeField.Modified => metadata.ModifiedAt,
        FileTimeField.Accessed => metadata.AccessedAt,
        FileTimeField.Changed => metadata.StatusChangedAt,
        _ => throw new ArgumentOutOfRangeException(nameof(field))
    };

    internal static FileTimeField? ParseName(string name)
    {
        if (name.Length == 0)
            return null;
        if (Matches("atime") || Matches("access") || Matches("use"))
            return FileTimeField.Accessed;
        if (Matches("ctime") || Matches("status"))
            return FileTimeField.Changed;
        if (Matches("mtime") || Matches("modification"))
            return FileTimeField.Modified;
        return null;

        bool Matches(string full) => full.StartsWith(name, StringComparison.Ordinal);
    }
}
