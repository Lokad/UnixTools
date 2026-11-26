using Lokad.UnixTools.Helpers;
using Lokad.UnixTools.Hosting.Files;

namespace Lokad.UnixTools.Tests;

public sealed class PermissionFormattingTests
{
    [Theory]
    [InlineData(FileAccessRights.None, "---------", "000")]
    [InlineData(FileAccessRights.Read, "r--r--r--", "444")]
    [InlineData(FileAccessRights.Write, "-w--w--w-", "222")]
    [InlineData(FileAccessRights.Execute, "--x--x--x", "111")]
    [InlineData(FileAccessRights.Read | FileAccessRights.Write, "rw-rw-rw-", "666")]
    [InlineData(FileAccessRights.Read | FileAccessRights.Execute, "r-xr-xr-x", "555")]
    [InlineData(FileAccessRights.Write | FileAccessRights.Execute, "-wx-wx-wx", "333")]
    [InlineData(FileAccessRights.Read | FileAccessRights.Write | FileAccessRights.Execute, "rwxrwxrwx", "777")]
    public void EffectiveAccess_FormatsIndependentRights(FileAccessRights access, string symbolic, string octal)
    {
        Assert.Equal("-" + symbolic, PermissionFormatting.FormatSymbolic(FilePathKind.File, access));
        Assert.Equal("d" + symbolic, PermissionFormatting.FormatSymbolic(FilePathKind.Directory, access));
        Assert.Equal("?" + symbolic, PermissionFormatting.FormatSymbolic(FilePathKind.Other, access));
        Assert.Equal(octal, PermissionFormatting.FormatOctal(access));
    }
}
