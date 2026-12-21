namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class EndToEndHarnessTests
{
    [Fact]
    public async Task ExpiredDeadlineIncludesScriptAfterEngineStops()
    {
        const string script = "printf 'expired'";
        var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([]),
            ReadOnlyMemory<byte>.Empty, TimeSpan.Zero);
        await using var host = result.Host;

        Assert.Equal(124, result.ExitCode);
        Assert.Contains("exceeded timeout", result.StdErr);
        Assert.Contains(script, result.StdErr);
    }
}
