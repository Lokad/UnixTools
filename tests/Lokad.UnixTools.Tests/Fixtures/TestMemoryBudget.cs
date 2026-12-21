using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

internal static class TestMemoryBudget
{
    // General fixtures leave ample room; exhaustion tests choose their own allowance.
    public const long DefaultBytes = 1024L * 1024 * 1024;
    public const long EvaluationBytes = 128L * 1024 * 1024;
    public const long FunctionFormattingBytes = 64L * 1024 * 1024;
    public const long TextToolBytes = 256L * 1024 * 1024;

    /// <summary>Measures one tool's peak reservation and verifies cleanup before a subsequent run.</summary>
    internal static async Task<long> RunWithinAsync(
        IShellTool tool, MockFileSystem fileSystem, int expectedExitCode, long limit)
    {
        var governor = new MemoryGovernor(limit);
        var original = fileSystem.MemoryBudget;
        fileSystem.MemoryBudget = governor;
        try
        {
            var status = await tool.ExecuteAsync(fileSystem, CancellationToken.None);
            Assert.Equal(0, governor.ReservedBytes);
            Assert.Equal(expectedExitCode, status);
            Assert.InRange(governor.PeakBytes, 1, limit);
            return governor.PeakBytes;
        }
        finally
        {
            fileSystem.MemoryBudget = original;
        }
    }
}
