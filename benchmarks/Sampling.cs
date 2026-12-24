using System.Diagnostics;

namespace Lokad.UnixTools.Benchmarks;

internal sealed record Pair(bool LinuxFirst, double ManagedMs, double LinuxMs, long Allocated, long Peak);
internal sealed record Distribution(double Median, double Spread)
{
    internal static Distribution From(IEnumerable<double> observations)
    {
        var sorted = observations.Order().ToArray();
        if (sorted.Length == 0 || sorted.Any(v => !double.IsFinite(v) || v < 0))
            throw new InvalidDataException("Missing or invalid observations.");
        var median = Percentile(0.5);
        var width = Percentile(0.75) - Percentile(0.25);
        return new(median, median == 0 ? (width == 0 ? 0 : double.PositiveInfinity) : width / median);

        double Percentile(double fraction)
        {
            var index = (sorted.Length - 1) * fraction;
            var lower = (int)index;
            return sorted[lower] + (sorted[(int)Math.Ceiling(index)] - sorted[lower]) * (index - lower);
        }
    }
}

internal sealed record Statistics(Distribution Managed, Distribution Linux, double Allocated, double Peak)
{
    internal double Gap => Managed.Median - Linux.Median;
    internal double Ratio => Managed.Median / Linux.Median;
    internal bool Noisy => Managed.Spread > 0.15 || Linux.Spread > 0.15;

    internal static Statistics From(IReadOnlyList<Pair> pairs)
    {
        if (pairs.Count != Sampling.Count ||
            pairs.Where((p, index) => p.LinuxFirst != (index % 2 == 0) || p.ManagedMs <= 0 || p.LinuxMs <= 0).Any())
            throw new InvalidDataException("Incomplete, unordered or invalid sample pairs.");
        return new(Distribution.From(pairs.Select(p => p.ManagedMs)), Distribution.From(pairs.Select(p => p.LinuxMs)),
            Distribution.From(pairs.Select(p => (double)p.Allocated)).Median,
            Distribution.From(pairs.Select(p => (double)p.Peak)).Median);
    }
}

internal sealed record Trial(string Id, string Scale, string Command)
{
    public Volume? Input { get; set; }
    public Outcome? Managed { get; set; }
    public Outcome? Reference { get; set; }
    public HostCounters? Operations { get; set; }
    public int ManagedBatch { get; set; }
    public int LinuxBatch { get; set; }
    public long LinuxEncoded { get; set; }
    public long ManagedEncoded { get; set; }
    public int Warmups { get; set; }
    public List<Pair> Pairs { get; init; } = [];
    public string? Failure { get; set; }
}

internal static class Sampling
{
    internal const int Count = 15;

    internal static async Task<Trial> RunAsync(Workload job, Scale scale, OutputStorage storage)
    {
        var trial = new Trial(job.Id, scale.Name, job.Command.Display);
        try
        {
            var fixtures = new Fixtures(scale);
            var fixture = await fixtures.CreateAsync(job.Input);
            trial.Input = fixtures.Describe(job, fixture);
            using var execution = new Execution(job, fixture, storage);
            var expected = await execution.VerifyAsync(trial);
            trial.LinuxEncoded = execution.LinuxEncoded;
            trial.ManagedEncoded = execution.ManagedEncoded;
            var timer = Stopwatch.StartNew();
            Measurement managed;
            do
            {
                managed = await execution.ManagedAsync();
                Validate(expected, managed, "managed warmup");
                trial.Warmups++;
            } while (trial.Warmups < 5 || (timer.Elapsed < TimeSpan.FromSeconds(2) && trial.Warmups < 2048));
            Validate(expected, await execution.NativeAsync(inspectInputs: false), "Linux warmup");
            var linux = await execution.NativeAsync(inspectInputs: false);
            Validate(expected, linux, "Linux warmup");

            // Avoid measuring process wakeup jitter on the first launch after a much longer managed job.
            // Keep each batch length fixed during collection and include every invocation.
            trial.ManagedBatch = BatchSize(managed);
            trial.LinuxBatch = BatchSize(linux);
            await CollectAsync(expected,
                () => BatchAsync(expected, execution.ManagedAsync, trial.ManagedBatch),
                () => BatchAsync(expected, () => execution.NativeAsync(inspectInputs: false), trial.LinuxBatch),
                trial.Pairs);

            var counters = new HostCounters();
            Validate(expected, await execution.ManagedAsync(counters), "diagnostic pass");
            trial.Operations = counters;
            Validate(expected, await execution.NativeAsync(inspectInputs: true), "Linux final check");
        }
        catch (Exception ex)
        {
            trial.Failure = ex.ToString();
        }
        return trial;
    }

    private static int BatchSize(Measurement warmup) =>
        (int)Math.Clamp(Math.Ceiling(8 / warmup.Milliseconds), 1, 8);

    internal static async Task<Measurement> BatchAsync(Outcome expected, Func<Task<Measurement>> run, int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        double ms = 0;
        long allocated = 0, peak = 0;
        for (var i = 0; i < count; i++)
        {
            var sample = await run();
            Validate(expected, sample, "sample");
            ms += sample.Milliseconds;
            allocated += sample.Allocated;
            peak = Math.Max(peak, sample.Peak);
        }
        return new Measurement(expected, ms / count, allocated / count, peak);
    }

    internal static async Task CollectAsync(Outcome expected, Func<Task<Measurement>> managed,
        Func<Task<Measurement>> linux, List<Pair> observations)
    {
        for (var i = 0; i < Count; i++)
        {
            var linuxFirst = i % 2 == 0;
            var first = await (linuxFirst ? linux() : managed());
            Validate(expected, first, linuxFirst ? "Linux" : "UnixTools");
            var second = await (linuxFirst ? managed() : linux());
            Validate(expected, second, linuxFirst ? "UnixTools" : "Linux");
            var (app, reference) = linuxFirst ? (second, first) : (first, second);
            observations.Add(new Pair(linuxFirst, app.Milliseconds, reference.Milliseconds, app.Allocated, app.Peak));
        }
    }

    private static void Validate(Outcome expected, Measurement measured, string stage)
    {
        if (expected.Difference(measured.Result) is { } problem)
            throw new InvalidDataException($"{stage}: {problem}");
    }
}
