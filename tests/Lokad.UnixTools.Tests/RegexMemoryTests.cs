using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Tree;
using Lokad.UnixTools.Hosting.Memory;

namespace Lokad.UnixTools.Tests;

public sealed class RegexMemoryTests
{
    [Theory]
    [InlineData("grep -E a", 2)]
    [InlineData("grep -oE a", 2)]
    [InlineData("grep -P a", 2)]
    [InlineData("sed -n /a/p", 2)]
    [InlineData("sed s/a/b/", 2)]
    [InlineData("nl -bpa", 1)]
    public async Task RefusedWorkspaceFailsTheCommandAndReleasesItsOwners(string command, int expectedStatus)
    {
        const long AllowanceBytes = 512 * 1024;
        var governor = new MemoryGovernor(AllowanceBytes);
        await using var host = new BasicShellHost(TreeSource.Source(TreeSource.File("input", "a\n")),
            StandardShellTools.Registry, new MemoryStore(), ShellCaptureLimits.Standard, governor);
        await host.FileTree.ListDirectoryAsync("/", CancellationToken.None);
        var baseline = governor.ReservedBytes;

        for (var invocation = 0; invocation < 3; invocation++)
        {
            Assert.Equal(expectedStatus, (await host.RunAsync(command + " /input >/dev/null", CancellationToken.None)).ExitCode);
            Assert.Equal(baseline, governor.ReservedBytes);
            Assert.Equal(0, (await host.RunAsync("true", CancellationToken.None)).ExitCode);
        }
        Assert.Contains("shared memory budget exhausted", host.StandardError.TextContent);
    }

    [Theory]
    [InlineData("grep -E '^(a)*$'")]
    [InlineData("grep -oE '^(a)*$'")]
    [InlineData("grep -P '^(a)*$'")]
    [InlineData("sed -n -E '/^(a)*$/p'")]
    [InlineData("sed -E 's/^(a)*$/b/'")]
    [InlineData("nl -bp'^\\(a\\)*$'")]
    public async Task NativeMatchingCannotOutgrowItsAdmittedWorkspace(string command)
    {
        const int LineLength = 30_000;
        const long AllowanceBytes = 8 * 1024 * 1024;
        var governor = new MemoryGovernor(AllowanceBytes);
        await using var host = new BasicShellHost(
            TreeSource.Source(TreeSource.File("input", new string('a', LineLength) + "\n")),
            StandardShellTools.Registry, new MemoryStore(), ShellCaptureLimits.Standard, governor);
        await host.FileTree.ListDirectoryAsync("/", CancellationToken.None);
        var baseline = governor.ReservedBytes;

        Assert.Equal(2, (await host.RunAsync(command + " /input >/dev/null", CancellationToken.None)).ExitCode);

        Assert.Contains("match", host.StandardError.TextContent);
        Assert.Equal(baseline, governor.ReservedBytes);
        Assert.Equal(0, (await host.RunAsync("true", CancellationToken.None)).ExitCode);
    }

    [Theory]
    [InlineData("grep -oE a", 2)]
    [InlineData("grep -oE -f /patterns", 2)]
    [InlineData("grep -oP -f /patterns", 2)]
    [InlineData("sed -n '/a/p; /b/p'", 2)]
    [InlineData("nl --body-numbering pa --header-numbering pb", 1)]
    public async Task RetainedMatchersShareTheAllowance(string command, int expectedStatus)
    {
        const long AllowanceBytes = 1536 * 1024;
        var governor = new MemoryGovernor(AllowanceBytes);
        await using var host = new BasicShellHost(TreeSource.Source(
            TreeSource.File("input", "ab\n"), TreeSource.File("patterns", "a\nb\n")),
            StandardShellTools.Registry, new MemoryStore(), ShellCaptureLimits.Standard, governor);
        await host.FileTree.ListDirectoryAsync("/", CancellationToken.None);
        var baseline = governor.ReservedBytes;

        Assert.Equal(expectedStatus, (await host.RunAsync(command + " /input >/dev/null", CancellationToken.None)).ExitCode);

        Assert.Contains("shared memory budget exhausted", host.StandardError.TextContent);
        Assert.Equal(baseline, governor.ReservedBytes);
        Assert.Equal(0, (await host.RunAsync("true", CancellationToken.None)).ExitCode);
    }
}
