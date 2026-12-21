using System;
using System.Text;

namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class StatTestsEndToEnd
{
    [Theory]
    [InlineData(@"--printf=%s -c '%n\n'", "/a\\n\n")]
    [InlineData(@"--format=%n --printf='%s\n'", "2\n")]
    [InlineData("-t -c %n", "/a\n")]
    [InlineData("-tc%n --terse", "/a\n")]
    [InlineData("--printf=%n -t --printf=%s", "2")]
    [InlineData("-c %s --format=%n", "/a\n")]
    [InlineData("--cached=al --cached=n -c%F", "regular file\n")]
    [InlineData("--printf='' -t", "")]
    [InlineData("-c '-%n'", "-/a\n")]
    public async Task LastExplicitFormatSelectsEscapingAndTerminator(string options, string expected)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "stat " + options + " /a", EndToEndHarness.BuildTree([("/a", "A\n")]));
        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.Equal(expected, result.StdOut);
    }

    [Theory]
    [InlineData("--cached=bad --cached=always")]
    [InlineData("--cached=")]
    public async Task InvalidCacheHintsFailBeforeLookup(string options)
    {
        await using var result = await EndToEndHarness.RunScriptAsync("stat " + options + " /missing", EndToEndHarness.BuildTree([]));
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("--cached", result.StdErr);
        Assert.DoesNotContain("missing", result.StdErr);
        Assert.Empty(result.StdOut);
    }

    [Fact]
    public async Task Stat_FileReadWritePermissions_UseWritableFormats()
    {
        var tree = TreeSource.Source(
            CreateFile(
                "writeable.txt",
                "data",
                statusChangedAt: new DateTimeOffset(2024, 01, 01, 00, 00, 00, TimeSpan.Zero),
                modifiedAt: new DateTimeOffset(2024, 01, 02, 00, 00, 00, TimeSpan.Zero),
                FileTreePermission.ReadWrite));

        await using var result = await EndToEndHarness.RunScriptAsync(
            "stat -c '%A|%a|%F' /writeable.txt",
            tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("-rwxrwxrwx|777|regular file\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Stat_FileReadOnlyPermissions_UseReadOnlyFormats()
    {
        var tree = TreeSource.Source(
            CreateFile(
                "readonly.txt",
                "data",
                statusChangedAt: new DateTimeOffset(2024, 01, 01, 00, 00, 00, TimeSpan.Zero),
                modifiedAt: new DateTimeOffset(2024, 01, 02, 00, 00, 00, TimeSpan.Zero),
                FileTreePermission.ReadOnly));

        await using var result = await EndToEndHarness.RunScriptAsync(
            "stat -c '%A|%a|%F' /readonly.txt",
            tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("-r-xr-xr-x|555|regular file\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Stat_DirectoryReadWritePermissions_UseWritableFormats()
    {
        var tree = TreeSource.Source(
            CreateDirectory(
                "workspace",
                statusChangedAt: new DateTimeOffset(2024, 01, 01, 00, 00, 00, TimeSpan.Zero),
                modifiedAt: new DateTimeOffset(2024, 01, 02, 00, 00, 00, TimeSpan.Zero),
                FileTreePermission.ReadWrite));

        await using var result = await EndToEndHarness.RunScriptAsync(
            "stat -c '%A|%a|%F' /workspace",
            tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("drwxrwxrwx|777|directory\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Stat_DirectoryReadOnlyPermissions_UseReadOnlyFormats()
    {
        var tree = TreeSource.Source(
            CreateDirectory(
                "archive",
                statusChangedAt: new DateTimeOffset(2024, 01, 01, 00, 00, 00, TimeSpan.Zero),
                modifiedAt: new DateTimeOffset(2024, 01, 02, 00, 00, 00, TimeSpan.Zero),
                FileTreePermission.ReadOnly));

        await using var result = await EndToEndHarness.RunScriptAsync(
            "stat -c '%A|%a|%F' /archive",
            tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("dr-xr-xr-x|555|directory\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Stat_CustomFormat_PrintsSupportedFileFields()
    {
        var statusChangedAt = new DateTimeOffset(2024, 01, 02, 03, 04, 05, TimeSpan.Zero);
        var modifiedAt = new DateTimeOffset(2024, 01, 03, 04, 05, 06, TimeSpan.Zero);
        var tree = TreeSource.Source(
            CreateFile("report.txt", "data", statusChangedAt, modifiedAt, FileTreePermission.ReadWrite));

        await using var result = await EndToEndHarness.RunScriptAsync(
            "stat -c '%n|%s|%F|%A|%a|%U|%G|%Y|%Z|%X' /report.txt",
            tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
            $"/report.txt|4|regular file|-rwxrwxrwx|777|lokad|lokad|{modifiedAt.ToUnixTimeSeconds()}|{statusChangedAt.ToUnixTimeSeconds()}|-\n",
            result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Stat_CustomFormat_PrintsSupportedDirectoryFields()
    {
        var statusChangedAt = new DateTimeOffset(2024, 02, 10, 08, 09, 10, TimeSpan.Zero);
        var modifiedAt = new DateTimeOffset(2024, 02, 11, 09, 10, 11, TimeSpan.Zero);
        var tree = TreeSource.Source(
            CreateDirectory("docs", statusChangedAt, modifiedAt, FileTreePermission.ReadOnly));

        await using var result = await EndToEndHarness.RunScriptAsync(
            "stat -c '%n|%s|%F|%A|%a|%U|%G|%Y|%Z|%X' /docs",
            tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
            $"/docs|0|directory|dr-xr-xr-x|555|lokad|lokad|{modifiedAt.ToUnixTimeSeconds()}|{statusChangedAt.ToUnixTimeSeconds()}|-\n",
            result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Stat_HumanReadableTimes_PreserveKnownFieldsAndMarkUnknownAccess()
    {
        var statusChangedAt = new DateTimeOffset(2024, 05, 06, 07, 08, 09, TimeSpan.Zero);
        var modifiedAt = new DateTimeOffset(2024, 05, 07, 08, 09, 10, TimeSpan.Zero);
        var tree = TreeSource.Source(
            CreateFile("times.txt", "abc", statusChangedAt, modifiedAt, FileTreePermission.ReadWrite));

        await using var result = await EndToEndHarness.RunScriptAsync(
            "stat -c '%x|%y|%z' /times.txt",
            tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
            $"-|{modifiedAt:yyyy-MM-dd HH:mm:ss zzz}|{statusChangedAt:yyyy-MM-dd HH:mm:ss zzz}\n",
            result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Stat_UnknownAccessTimeDoesNotUseChangeTime()
    {
        var statusChangedAt = new DateTimeOffset(2024, 06, 01, 10, 11, 12, TimeSpan.Zero);
        var modifiedAt = new DateTimeOffset(2024, 06, 03, 10, 11, 12, TimeSpan.Zero);
        var tree = TreeSource.Source(
            CreateFile("access.txt", "abcd", statusChangedAt, modifiedAt, FileTreePermission.ReadWrite));

        await using var result = await EndToEndHarness.RunScriptAsync(
            "stat -c '%X|%Z' /access.txt",
            tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal($"-|{statusChangedAt.ToUnixTimeSeconds()}\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Stat_Terse_PrintsSupportedSubsetOnly()
    {
        var statusChangedAt = new DateTimeOffset(2024, 03, 12, 13, 14, 15, TimeSpan.Zero);
        var modifiedAt = new DateTimeOffset(2024, 03, 13, 14, 15, 16, TimeSpan.Zero);
        var tree = TreeSource.Source(
            CreateFile("archive.bin", "payload", statusChangedAt, modifiedAt, FileTreePermission.ReadOnly));

        await using var result = await EndToEndHarness.RunScriptAsync("stat -t /archive.bin", tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(
            $"/archive.bin 7 regular file 555 lokad lokad - {modifiedAt.ToUnixTimeSeconds()} {statusChangedAt.ToUnixTimeSeconds()}\n",
            result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Stat_Printf_DoesNotAddTrailingNewline()
    {
        var tree = EndToEndHarness.BuildTree([("/note.txt", "hello")]);

        await using var result = await EndToEndHarness.RunScriptAsync(
            "stat --printf '%n|%s' /note.txt",
            tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("/note.txt|5", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Stat_Printf_InterpretsBackslashEscapes()
    {
        var tree = EndToEndHarness.BuildTree([("/note.txt", "hello")]);

        await using var result = await EndToEndHarness.RunScriptAsync(
            @"stat --printf '%n\n%s\n' /note.txt",
            tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("/note.txt\n5\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Stat_MultiplePaths_PrintOneRecordPerPath()
    {
        var tree = EndToEndHarness.BuildTree([
            ("/alpha.txt", "abc"),
            ("/beta.txt", "hello")
        ]);

        await using var result = await EndToEndHarness.RunScriptAsync(
            "stat -c '%n|%s' /alpha.txt /beta.txt",
            tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("/alpha.txt|3\n/beta.txt|5\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Theory]
    [InlineData("always")]
    [InlineData("never")]
    [InlineData("default")]
    public async Task Stat_CachedOption_IsAcceptedAndIgnored(string mode)
    {
        var modifiedAt = new DateTimeOffset(2024, 04, 20, 01, 02, 03, TimeSpan.Zero);
        var tree = EndToEndHarness.BuildTree(
            Array.Empty<(string Path, DateTimeOffset ModifiedAt)>(),
            [("/note.txt", "hello", modifiedAt)]);

        await using var result = await EndToEndHarness.RunScriptAsync(
            $"stat --cached={mode} -c '%n|%s|%Y' /note.txt",
            tree);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal($"/note.txt|5|{modifiedAt.ToUnixTimeSeconds()}\n", result.StdOut);
        Assert.Equal(string.Empty, result.StdErr);
    }

    [Fact]
    public async Task Stat_UnsupportedInodeDirective_IsRejected()
    {
        var tree = EndToEndHarness.BuildTree([("/note.txt", "hello")]);

        await using var result = await EndToEndHarness.RunScriptAsync("stat -c '%i' /note.txt", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal("'%i' is not supported on this system.\n", result.StdErr);
    }

    [Fact]
    public async Task Stat_UnsupportedHardLinkDirective_IsRejected()
    {
        var tree = EndToEndHarness.BuildTree([("/note.txt", "hello")]);

        await using var result = await EndToEndHarness.RunScriptAsync("stat -c '%h' /note.txt", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal("'%h' is not supported on this system.\n", result.StdErr);
    }

    [Fact]
    public async Task Stat_UnsupportedDeviceDirective_IsRejected()
    {
        var tree = EndToEndHarness.BuildTree([("/note.txt", "hello")]);

        await using var result = await EndToEndHarness.RunScriptAsync("stat -c '%d' /note.txt", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
        Assert.Equal("'%d' is not supported on this system.\n", result.StdErr);
    }

    [Fact]
    public async Task Stat_FileSystemMode_IsRejected()
    {
        var tree = EndToEndHarness.BuildTree([("/note.txt", "hello")]);

        await using var result = await EndToEndHarness.RunScriptAsync("stat -f /note.txt", tree);

        Assert.Equal(1, result.ExitCode);
        Assert.Equal(string.Empty, result.StdOut);
    }

    private static FileTreeSourceFile CreateFile(
        string name,
        string content,
        DateTimeOffset statusChangedAt,
        DateTimeOffset modifiedAt,
        FileTreePermission permission)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        return new FileTreeSourceFile(
            name,
            statusChangedAt,
            modifiedAt,
            new FileTreeContentHandle(bytes.LongLength, bytes, blob: null),
            permission);
    }

    private static FileTreeSourceDirectory CreateDirectory(
        string name,
        DateTimeOffset statusChangedAt,
        DateTimeOffset modifiedAt,
        FileTreePermission permission,
        params FileTreeSourceNode[] children) =>
        new(name, statusChangedAt, modifiedAt, children, permission);
}
