namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class EndToEndHarnessTests
{
    [Fact]
    public async Task FixturePreservesWhitespaceAndDistinctFileNames()
    {
        var tree = EndToEndHarness.BuildTree(["/d ", "/ "],
            [("/d /a", "plain"), ("/d /a ", "one"), ("/d /a  ", "two"), ("/ / ", "spaces")]);
        await using var result = await EndToEndHarness.RunScriptAsync(":", tree);
        Assert.Equal(0, result.ExitCode);
        Assert.True(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/d "));
        Assert.False(await EndToEndHarness.DirectoryExistsAsync(result.Host, "/d"));
        foreach (var (path, value) in new[] { ("/d /a", "plain"), ("/d /a ", "one"), ("/d /a  ", "two"), ("/ / ", "spaces") })
            Assert.Equal(System.Text.Encoding.UTF8.GetBytes(value), await EndToEndHarness.ReadFileBytesAsync(result.Host, path));
    }

    [Fact]
    public async Task ExpiredDeadlineIncludesScriptAfterEngineStops()
    {
        const string script = "printf 'expired'";
        await using var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([]),
            ReadOnlyMemory<byte>.Empty, TimeSpan.Zero);

        Assert.Equal(124, result.ExitCode);
        Assert.Contains("exceeded timeout", result.StdErr);
        Assert.Contains(script, result.StdErr);
    }

    [Fact]
    public async Task ResultReleasesOnlyTheHostCreatedByTheHarness()
    {
        var owner = await EndToEndHarness.RunScriptAsync("printf 'first'", EndToEndHarness.BuildTree([]));
        var host = owner.Host;
        await using (owner)
        {
            await using (var borrowed = await EndToEndHarness.RunScriptAsync("printf 'second'", host))
                Assert.Equal(0, borrowed.ExitCode);

            Assert.NotEmpty(host.RegisteredDescriptors);
            Assert.Equal("firstsecond"u8.ToArray(), host.StandardOutput.Content.ToArray());
        }
        Assert.Empty(host.RegisteredDescriptors);
    }
}
