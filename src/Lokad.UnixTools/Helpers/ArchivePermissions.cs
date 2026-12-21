using System;

namespace Lokad.UnixTools.Helpers;

/// <summary>Formats the separate owner, group, other and special bits carried by archive entries.</summary>
internal static class ArchivePermissions
{
    internal static string Format(char type, uint mode)
    {
        Span<char> result = stackalloc char[10];
        result[0] = type;
        for (var bit = 0; bit < 9; bit++)
            result[9 - bit] = (mode & (1u << bit)) == 0 ? '-' : "xwr"[bit % 3];
        if ((mode & 0x800) != 0) result[3] = result[3] == 'x' ? 's' : 'S';
        if ((mode & 0x400) != 0) result[6] = result[6] == 'x' ? 's' : 'S';
        if ((mode & 0x200) != 0) result[9] = result[9] == 'x' ? 't' : 'T';
        return new string(result);
    }
}
