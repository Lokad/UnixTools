using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools.Tests;

public sealed class SearchPatternMemoryTests
{
    [Theory]
    [InlineData("grep")]
    [InlineData("rg")]
    public async Task PatternFilesReserveEntriesTogether(string command)
    {
        const int patternCount = 1024;
        const long memoryBudgetBytes = 8 * 1024 * 1024;
        var governor = new MemoryGovernor(memoryBudgetBytes);
        var budget = new CountingMemoryBudget(governor);
        await using var host = new BasicShellHost(TreeSource.Source(
            TreeSource.File("patterns", string.Concat(Enumerable.Repeat("needle\n", patternCount))),
            TreeSource.File("input", "needle\n")),
            StandardShellTools.Registry, new MemoryStore(), ShellCaptureLimits.Standard, budget);

        var result = await host.RunAsync($"{command} -F -f /patterns /input", CancellationToken.None);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(command == "rg" ? "/input:needle\n" : "needle\n", host.StandardOutput.TextContent);
        Assert.InRange(budget.AdmissionCalls, 1, patternCount / 8);
    }

    [Theory]
    [InlineData("grep", false, false)]
    [InlineData("grep", false, true)]
    [InlineData("grep", true, true)]
    [InlineData("rg", false, false)]
    [InlineData("rg", false, true)]
    [InlineData("rg", true, true)]
    public async Task PatternsShareTheAllowanceAndReleaseIt(string command, bool inline, bool sufficientMemory)
    {
        const int PatternBytes = 16 * 1024;
        const long RefusedBudgetBytes = 128 * 1024;
        const long AcceptedBudgetBytes = 8 * 1024 * 1024;
        const int InvocationCount = 3;
        var pattern = new string('x', PatternBytes);
        var governor = new MemoryGovernor(sufficientMemory ? AcceptedBudgetBytes : RefusedBudgetBytes);
        await using var host = new BasicShellHost(
            TreeSource.Source(TreeSource.File("patterns", pattern), TreeSource.File("input", "none\n")),
            StandardShellTools.Registry, new MemoryStore(), ShellCaptureLimits.Standard, governor);
        await host.FileTree.ListDirectoryAsync("/", CancellationToken.None);
        var baseline = governor.ReservedBytes;
        var patterns = inline ? $"'{pattern}'" : "-f /patterns";

        for (var index = 0; index < InvocationCount; index++)
        {
            var result = await host.RunAsync($"{command} -F {patterns} /input >/dev/null 2>/dev/null", CancellationToken.None);

            Assert.Equal(sufficientMemory ? 1 : 2, result.ExitCode);
            Assert.Equal(baseline, governor.ReservedBytes);
        }
        Assert.Empty(host.StandardError.TextContent);
    }

    [Theory]
    [InlineData("grep")]
    [InlineData("rg")]
    public async Task FailedCompilationReleasesPatternMemory(string command)
    {
        const long MemoryBudgetBytes = 1024 * 1024;
        var governor = new MemoryGovernor(MemoryBudgetBytes);
        await using var host = new BasicShellHost(
            TreeSource.Source(TreeSource.File("patterns", "["), TreeSource.File("input", "none\n")),
            StandardShellTools.Registry, new MemoryStore(), ShellCaptureLimits.Standard, governor);
        await host.FileTree.ListDirectoryAsync("/", CancellationToken.None);
        var baseline = governor.ReservedBytes;

        var result = await host.RunAsync($"{command} -f /patterns /input", CancellationToken.None);

        Assert.Equal(2, result.ExitCode);
        Assert.NotEmpty(host.StandardError.TextContent);
        Assert.Equal(baseline, governor.ReservedBytes);
    }
}
