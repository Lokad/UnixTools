using System.Globalization;

namespace Lokad.UnixTools.Tests.EndToEnd;

public sealed class DateTestsEndToEnd
{
    [Fact]
    public async Task RegistryAndComposition_UseCurrentTime()
    {
        var before = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        await using var result = await EndToEndHarness.RunScriptAsync(
            "which date; command -v date; stamp=$(/usr/bin/date -u +%s); echo \"$stamp\" > /time; cat /time | cat",
            EndToEndHarness.BuildTree([]));
        var after = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        var lines = result.StdOut.Split('\n');
        Assert.Equal(4, lines.Length);
        Assert.Equal("/usr/bin/date", lines[0]);
        Assert.Equal("/usr/bin/date", lines[1]);
        Assert.InRange(long.Parse(lines[2], CultureInfo.InvariantCulture), before, after);
        Assert.Empty(lines[3]);
    }

    [Fact]
    public async Task TimezoneEnvironment_DoesNotChangeUtcOutput()
    {
        await using var result = await EndToEndHarness.RunScriptAsync(
            "TZ=America/New_York date '+%Z %z' | cat; date --utc '+%Z %:z' > /time; cat /time",
            EndToEndHarness.BuildTree([]));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("UTC +0000\nUTC +00:00\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task IsoOutput_UsesUtcThroughRegistryAndRedirection()
    {
        var before = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        await using var result = await EndToEndHarness.RunScriptAsync(
            "TZ=America/New_York /usr/bin/date -uIs > /stamp; cat /stamp | cat",
            EndToEndHarness.BuildTree([]));
        var after = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        Assert.Equal(0, result.ExitCode);
        Assert.Empty(result.StdErr);
        Assert.EndsWith("+00:00\n", result.StdOut);
        var timestamp = DateTimeOffset.ParseExact(result.StdOut.TrimEnd('\n'),
            "yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture);
        Assert.InRange(timestamp.ToUnixTimeSeconds(), before, after);
    }

    [Theory]
    [InlineData("date 092213122026")]
    [InlineData("date -s '2026-09-22'")]
    [InlineData("date --set='2026-09-22'")]
    [InlineData("date -r /input")]
    [InlineData("date +%s +%Y")]
    public async Task InvalidArgumentsOrMissingPaths_ReportFailure(string script)
    {
        await using var result = await EndToEndHarness.RunScriptAsync(script, EndToEndHarness.BuildTree([]));

        Assert.Equal(1, result.ExitCode);
        Assert.Empty(result.StdOut);
        Assert.StartsWith("date: ", result.StdErr);
    }

    [Fact]
    public async Task Help_ExplainsUtcAndReadOnlyScope()
    {
        await using var result = await EndToEndHarness.RunScriptAsync("date --help", EndToEndHarness.BuildTree([]));

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("UTC", result.StdOut);
        Assert.Contains("-I[FMT]", result.StdOut);
        Assert.Contains("--iso-8601[=FMT]", result.StdOut);
        Assert.Contains("--date=STRING", result.StdOut);
        Assert.Contains("clock modification are unsupported.", result.StdOut);
        Assert.DoesNotContain("\r", result.StdOut);
        Assert.Empty(result.StdErr);
    }

    [Fact]
    public async Task InputConversion_SelectsMondayFilesAndSupportsBatchPipelines()
    {
        await using var result = await EndToEndHarness.RunScriptAsync("""
            for d in 2026-01-04 2026-01-05 2026-01-06; do
              if [ "$(/usr/bin/date -d "$d" +%u)" = 1 ]; then echo "$d"; fi
            done > /mondays
            cat /mondays
            printf '%s\n' 2026-01-05 2026-01-06 | date --file=- '+%F %G-W%V %u'
            stamp=$(date -d '@0.123456789' --rfc-3339=ns)
            date --date="$stamp" '+%s.%N'
            """.ReplaceLineEndings("\n"), EndToEndHarness.BuildTree([]));

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("2026-01-05\n2026-01-05 2026-W02 1\n2026-01-06 2026-W02 2\n0.123456789\n", result.StdOut);
        Assert.Empty(result.StdErr);
    }
}
