namespace Lokad.UnixTools.Benchmarks.Tests;

public sealed class SamplingTests
{
    private static readonly Outcome Expected = new Outcome(0, Digest.Empty, Digest.Empty, Effects.None);

    [Fact]
    public async Task Sampler_alternates_and_keeps_allocations_with_the_managed_side()
    {
        var order = new List<string>();
        var pairs = new List<Pair>();
        Task<Measurement> Invoke(string side, int time)
        {
            order.Add(side);
            return Task.FromResult(new Measurement(Expected, time, time * 10, time * 5));
        }
        await Sampling.CollectAsync(Expected, () => Invoke("managed", 8), () => Invoke("linux", 2), pairs);
        Assert.Equal(["linux", "managed", "managed", "linux"], order.Take(4));
        Assert.Equal(30, order.Count);
        var stats = Statistics.From(pairs);
        Assert.False(stats.Noisy);
        Assert.Equal(4, stats.Ratio);
        Assert.Equal(6, stats.Gap);
        Assert.Equal(80, stats.Allocated);
        Assert.Equal(40, stats.Peak);
    }

    [Fact]
    public async Task Wrong_output_stops_sampling_and_preserves_earlier_pairs()
    {
        var pairs = new List<Pair>();
        var calls = 0;
        var valid = new Measurement(Expected, 1, 0, 0);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            Sampling.CollectAsync(Expected, () => Task.FromResult(++calls == 3
                ? valid with { Result = Expected with { Exit = 1 } } : valid), () => Task.FromResult(valid), pairs));
        Assert.Equal(2, pairs.Count);
        Assert.Throws<InvalidDataException>(() => Statistics.From(pairs));
    }

    [Fact]
    public void Spread_uses_interpolated_quartiles_and_median()
    {
        var distribution = Distribution.From([15, 5, 11, 9]);
        Assert.Equal(10, distribution.Median);
        Assert.Equal(0.4, distribution.Spread, 6);
    }

    [Fact]
    public async Task Batches_average_invocation_cost_retain_peak_and_validate_every_result()
    {
        var calls = 0;
        Task<Measurement> Run() => Task.FromResult(new Measurement(Expected, ++calls, calls * 10, calls * 5));
        var sample = await Sampling.BatchAsync(Expected, Run, 3);
        Assert.Equal(2, sample.Milliseconds);
        Assert.Equal(20, sample.Allocated);
        Assert.Equal(15, sample.Peak);
        await Assert.ThrowsAsync<InvalidDataException>(() => Sampling.BatchAsync(Expected,
            () => Task.FromResult(sample with { Result = ++calls == 5 ? Expected with { Exit = 2 } : Expected }), 3));
        Assert.Equal(5, calls);
    }

    [Fact]
    public async Task Diagnostic_pass_counts_both_pipe_endpoints()
    {
        if (!OperatingSystem.IsLinux()) return;
        var fixture = new Fixtures(Scale.Small).Create(Input.Events);
        using var session = new Execution(Catalog.Jobs.Single(job => job.Id == "transfer-count"), fixture, OutputStorage.Cas);
        var counters = new HostCounters();
        var result = await session.ManagedAsync(counters);
        Assert.Equal(0, result.Result.Exit);
        Assert.True(counters.PipeWrites > 0);
        Assert.True(counters.PipeReads > 0);
        Assert.Equal(fixture.Volume.Bytes, counters.PipeWriteBytes);
        Assert.Equal(fixture.Volume.Bytes, counters.PipeReadBytes);
        Assert.Equal(1, counters.Opens);
    }
}
