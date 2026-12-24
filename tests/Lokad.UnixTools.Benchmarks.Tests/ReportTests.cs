namespace Lokad.UnixTools.Benchmarks.Tests;

public sealed class ReportTests
{
    [Fact]
    public void Ranks_by_absolute_gap_and_preserves_units()
    {
        var report = Report.Render(Run(Job("fast", 4, 1), Job("slow", 18, 12)), null);
        Assert.True(report.IndexOf("| slow |", StringComparison.Ordinal) < report.IndexOf("| fast |", StringComparison.Ordinal));
        Assert.Contains("250 MiB/s", report);
        Assert.Contains("10 B/row", report);
        Assert.Contains("| 3 | 4×", report);
    }

    [Fact]
    public void Both_sides_can_make_a_result_inconclusive()
    {
        var noisy = Job("example", 2, 1);
        for (var i = 0; i < 6; i++)
            noisy.Pairs[i] = noisy.Pairs[i] with { LinuxMs = 5 };
        var report = Report.Render(Run(noisy), null);
        Assert.Contains("inconclusive", report);
        Assert.DoesNotContain("2×", report);
        Assert.Contains("2×", Report.Render(Run(noisy, Job("example", 2, 1)), null));
    }

    [Fact]
    public void Reports_command_text_expanded_bytes_and_encoding_sizes_with_host_counts()
    {
        var job = Job("pipeline", 2, 1) with
        {
            Command = "cat data | gzip",
            Input = new Volume(100, 500, 1, 25, 3, "fixture"),
            ManagedEncoded = 75,
            LinuxEncoded = 68,
            Operations = new HostCounters { Reads = 3, Writes = 4, PipeWriteBytes = 500 }
        };
        var report = Report.Render(Run(job), null);
        Assert.Contains("`cat data \\| gzip`", report);
        Assert.Contains("| pipeline | 100 | 500 | 25 | 1 | 0 | 3 | 0 | 0 | 75 / 68 | 3 | 4 | 500 |", report);
    }

    [Fact]
    public void Failed_repeat_excludes_the_original_timing_and_preserves_the_failure()
    {
        var noisy = Job("example", 2, 1);
        for (var i = 0; i < 6; i++)
            noisy.Pairs[i] = noisy.Pairs[i] with { ManagedMs = 5 };
        var failure = new Trial("example", "small", "tool") { Failure = "timed out" };
        var run = Run(noisy, failure);
        var report = Report.Render(run, null);
        Assert.Contains("Failed small/example after 0 pairs. timed out", report);
        Assert.DoesNotContain("MiB/s", report);
        Assert.Throws<InvalidDataException>(() => Report.Render(Run(noisy, failure, noisy), null));
        Assert.Throws<InvalidDataException>(() => Report.Render(run, Run(failure with { Id = "other" })));
    }

    [Fact]
    public void Missing_data_or_incompatible_runs_cannot_produce_a_comparison()
    {
        var old = Run(Job("job", 1, 1));
        var job = Job("job", 2, 1);
        var run = Run(job);
        Assert.Contains("change 100%", Report.Render(run, old));
        Assert.Throws<InvalidDataException>(() => Report.Render(run, old with { Policy = "other" }));
        Assert.Throws<InvalidDataException>(() => Report.Render(run, old with { Storage = OutputStorage.Tmpfs }));
        Assert.Throws<InvalidDataException>(() => Report.Render(run, Run(Job("another", 2, 1))));
        job.Input = new Volume(10, 10, 1, 1, 1, "other fixture");
        Assert.Throws<InvalidDataException>(() => Report.Render(run, old));
        job.Pairs.Clear();
        Assert.Throws<InvalidDataException>(() => Report.Render(run, null));
    }

    private static Evidence Run(params Trial[] trials) =>
        new(Evidence.Version, DateTimeOffset.UnixEpoch, new Machine("Linux", "cpu", "0", "11", "11", "rev", false,
            "build", []), "test", [.. trials]);

    private static Trial Job(string id, int managed, int linux) =>
        new(id, "small", "tool")
        {
            Input = new Volume(1048576, 1048576, 1, 100, 1, "fixture"),
            Reference = new Outcome(0, Digest.Empty, Digest.Empty, Effects.None),
            Managed = new Outcome(0, Digest.Empty, Digest.Empty, Effects.None),
            ManagedBatch = 1,
            LinuxBatch = 1,
            Operations = new HostCounters(),
            Warmups = 5,
            Pairs = Enumerable.Range(0, Sampling.Count).Select(i => new Pair(i % 2 == 0, managed, linux, 1000, 100)).ToList()
        };
}
