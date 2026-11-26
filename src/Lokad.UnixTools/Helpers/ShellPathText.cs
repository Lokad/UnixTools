using System;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Helpers;

/// <summary>Provides lexical basename and dirname operations over Unix-style path bytes.</summary>
internal static class ShellPathText
{
    public static ShellValue GetBaseName(ShellValue path)
    {
        if (path.IsEmpty)
            return ShellValue.Empty;

        var end = GetTrimmedEnd(path);
        if (end == 0)
            return ShellValue.FromText("/");

        var lastSlash = path.Bytes.Span[..end].LastIndexOf((byte)'/');
        return ShellValue.FromBytes(lastSlash < 0 ? path.Bytes[..end] : path.Bytes[(lastSlash + 1)..end]);
    }

    public static ShellValue GetDirectoryName(ShellValue path)
    {
        if (path.IsEmpty)
            return ShellValue.FromText(".");

        var end = GetTrimmedEnd(path);
        if (end == 0)
            return ShellValue.FromText("/");

        var slash = path.Bytes.Span[..end].LastIndexOf((byte)'/');
        if (slash < 0)
            return ShellValue.FromText(".");

        while (slash > 0 && path.Bytes.Span[slash - 1] == '/')
            slash--;

        return slash == 0 ? ShellValue.FromText("/") : ShellValue.FromBytes(path.Bytes[..slash]);
    }

    private static int GetTrimmedEnd(ShellValue path)
    {
        var end = path.Bytes.Length;
        while (end > 0 && path.Bytes.Span[end - 1] == '/')
            end--;
        return end;
    }
}
