using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Tests;

public sealed class GrepFixedMatcherTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CancellationInterruptsOneLongPatternOrOneLongRecord(bool building)
    {
        using var cancellation = new CancellationTokenSource();
        var input = new byte[32 * 1024];
        input.AsSpan().Fill((byte)'a');
        var interruptedAt = 0;
        void Observe(int offset)
        {
            if (offset > 0)
            {
                interruptedAt = offset;
                cancellation.Cancel();
            }
        }

        var error = Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            var plan = new Grep.FixedStringSearchPlan(
                [building ? input : "b"u8.ToArray()], ignoreCase: false, buildOnlyMatchIndex: true,
                Observe, cancellation.Token);
            if (building)
                Assert.Fail("Compilation returned after cancellation");
            plan.Contains(input, wordMatch: false);
        });
        Assert.InRange(interruptedAt, 1, input.Length - 1);
        Assert.Equal(cancellation.Token, error.CancellationToken);
    }

    [Theory]
    [InlineData("-Fiob", "0:ABa\n3:ba\n6:aB\n")]
    [InlineData("-Fiwob", "6:aB\n")]
    [InlineData("-Fix", "")]
    public async Task CaseEquivalentTerminalsRetainLongestEligibleSpan(string options, string output)
    {
        var host = new MockFileSystem();
        host.SetStandardInput("ABaba aB\n");
        var tool = Assert.IsType<Grep>(Grep.TryParse(BuildInvocation(
            "grep", options, "-ea", "-eA", "-eaB", "-eAb", "-eABA", "-eba"), UnixToolOptions.Default));

        Assert.Equal(output.Length == 0 ? 1 : 0, await tool.ExecuteAsync(host, CancellationToken.None));
        Assert.Equal(output, host.GetOutput(FileDescriptor.StdOut));
        Assert.Empty(host.GetOutputBytes(FileDescriptor.StdErr));
    }
}
