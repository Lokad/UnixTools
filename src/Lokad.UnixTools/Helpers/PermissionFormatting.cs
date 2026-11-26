using Lokad.UnixTools.Files;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Helpers;

/// <summary>
/// Formats effective access using GNU-like symbolic and octal displays.
/// The same rights repeat for each class; these are not stored Unix mode bits.
/// </summary>
public static class PermissionFormatting
{
    public static string FormatSymbolic(FilePathKind kind, FileAccessRights effectiveAccess)
    {
        var type = kind switch
        {
            FilePathKind.Directory => 'd',
            FilePathKind.File => '-',
            FilePathKind.BlockDevice => 'b',
            FilePathKind.CharacterDevice => 'c',
            FilePathKind.Fifo => 'p',
            FilePathKind.Socket => 's',
            FilePathKind.SymbolicLink => 'l',
            _ => '?'
        };
        var read = (effectiveAccess & FileAccessRights.Read) != 0 ? 'r' : '-';
        var write = (effectiveAccess & FileAccessRights.Write) != 0 ? 'w' : '-';
        var execute = (effectiveAccess & FileAccessRights.Execute) != 0 ? 'x' : '-';
        return $"{type}{read}{write}{execute}{read}{write}{execute}{read}{write}{execute}";
    }

    public static string FormatOctal(FileAccessRights effectiveAccess)
    {
        var digit = ((effectiveAccess & FileAccessRights.Read) != 0 ? 4 : 0)
            + ((effectiveAccess & FileAccessRights.Write) != 0 ? 2 : 0)
            + ((effectiveAccess & FileAccessRights.Execute) != 0 ? 1 : 0);
        return new string((char)('0' + digit), 3);
    }
}
