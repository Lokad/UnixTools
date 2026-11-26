using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Hosting.Memory;
using BashMemoryBudgetExceededException = Lokad.Bash.Memory.MemoryBudgetExceededException;
using BashPipeDescriptors = Lokad.Bash.Files.PipeDescriptors;

namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class BashHostAdapterTests
{
    [Fact]
    public async Task Pipe_write_reports_host_budget_refusal_to_Bash()
    {
        var memory = new MemoryGovernor(TestMemoryBudget.DefaultBytes);
        await using var host = new BasicShellHost(TreeSource.Empty(), StandardShellTools.Registry,
            new MemoryStore(), ShellCaptureLimits.Standard, memory);
        var adapter = host.ForBash();
        var pipe = Assert.IsType<BashPipeDescriptors>((await adapter.CreatePipeAsync(
            CancellationToken.None, CancellationToken.None)).Descriptors);
        using var reservation = memory.Reserve(memory.LimitBytes - memory.ReservedBytes);

        await Assert.ThrowsAsync<BashMemoryBudgetExceededException>(() =>
            adapter.WriteAsync(pipe.Write, new byte[] { 1 }, CancellationToken.None).AsTask());
    }
}
