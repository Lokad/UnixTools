using System.Text.Json;

namespace Lokad.UnixTools.Benchmarks;

internal static class Driver
{
    internal static async Task<int> RunAsync(string[] args)
    {
        if (args is ["worker", var workerId, var workerScale, var workerStorage] &&
            ParseStorage(workerStorage) is { } backend)
        {
            var work = Catalog.Jobs.Single(j => j.Id == workerId);
            var scale = Scale.All.Single(s => s.Name == workerScale);
            Console.WriteLine(JsonSerializer.Serialize(await Sampling.RunAsync(work, scale, backend), Evidence.Json));
            return 0;
        }
        if (args.Length % 2 == 0 || args[0] is not ("verify" or "compare" or "report"))
            return Usage();
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 1; i < args.Length; i += 2)
            if (args[i] is not ("--scale" or "--case" or "--out" or "--input" or "--baseline" or "--storage") ||
                !options.TryAdd(args[i], args[i + 1]))
                return Usage();
        if (args[0] == "report")
        {
            if (!options.TryGetValue("--input", out var input) || !options.TryGetValue("--out", out var output) ||
                options.ContainsKey("--scale") || options.ContainsKey("--case") || options.ContainsKey("--storage"))
                return Usage();
            return Report.Write(input, output, options.GetValueOrDefault("--baseline"));
        }
        if (options.ContainsKey("--input") || options.ContainsKey("--baseline") ||
            ParseStorage(options.GetValueOrDefault("--storage", "cas")) is not { } storage)
            return Usage();
        var size = options.GetValueOrDefault("--scale", "small");
        var scales = size == "all" ? Scale.Standard : Scale.All.Where(s => s.Name == size).ToArray();
        var jobs = SelectJobs(storage, size, options.GetValueOrDefault("--case"));
        if (scales.Count == 0 || jobs.Length == 0)
            return Usage();
        if (!OperatingSystem.IsLinux())
        {
            Console.Error.WriteLine("The reference comparison requires Linux.");
            return 2;
        }

        if (args[0] == "compare")
        {
#if DEBUG
            Console.Error.WriteLine("Run comparisons in Release.");
            return 2;
#else
            if (!options.TryGetValue("--out", out var path)) return Usage();
            return await CompareAsync(scales, jobs, storage, path);
#endif
        }
        if (options.ContainsKey("--out")) return Usage();
        var errors = 0;
        foreach (var scale in scales)
        {
            var fixtures = new Fixtures(scale);
            foreach (var job in jobs)
            {
                try
                {
                    var fixture = await fixtures.CreateAsync(job.Input);
                    using var execution = new Execution(job, fixture, storage);
                    var result = await execution.VerifyAsync();
                    Console.WriteLine($"{scale.Name}/{job.Id} verified, {result.Stdout.Length} bytes on stdout, " +
                        $"{result.Effects.Length} file bytes");
                }
                catch (Exception e)
                {
                    errors++;
                    Console.Error.WriteLine($"{scale.Name}/{job.Id} failed: {e}");
                }
            }
        }
        return errors == 0 ? 0 : 1;
    }

    private static async Task<int> CompareAsync(IReadOnlyList<Scale> scales, Workload[] jobs,
        OutputStorage storage, string output)
    {
        var evidence = new Evidence(Evidence.Version, DateTimeOffset.UtcNow, await Machine.IdentifyAsync(),
            Evidence.Configuration, []) { Storage = storage };
        foreach (var scale in scales)
        foreach (var job in jobs)
        {
            for (var attempt = 1; attempt <= 2; attempt++)
            {
                var trial = await Evidence.LaunchAsync(job, scale, storage);
                evidence.Trials.Add(trial);
                evidence.Save(output);
                var label = $"{scale.Name}/{job.Id} #{attempt}";
                if (trial.Failure is { } failure)
                {
                    Console.Error.WriteLine($"{label} failed: {failure}");
                    break;
                }
                var stats = Statistics.From(trial.Pairs);
                Console.WriteLine($"{label}: {stats.Managed.Median:F3} vs {stats.Linux.Median:F3} ms " +
                    (stats.Noisy ? "inconclusive" : $"{stats.Ratio:F2}x"));
                if (!stats.Noisy) break;
            }
        }
        return evidence.Trials.Any(t => t.Failure != null) ? 1 : 0;
    }

    internal static Workload[] SelectJobs(OutputStorage storage, string size, string? id) =>
        Catalog.Jobs
            .Where(j => storage == OutputStorage.Cas || Catalog.WritesFileContents(j))
            .Where(j => id != null ? j.Id == id : size != "pilot" || Catalog.IsPilot(j))
            .ToArray();

    internal static OutputStorage? ParseStorage(string name) => name switch
    {
        "cas" => OutputStorage.Cas,
        "tmpfs" => OutputStorage.Tmpfs,
        _ => null
    };

    private static int Usage()
    {
        Console.Error.WriteLine("verify [--scale small|medium|large|pilot|all|intermediate|dense|wide|deep] [--case ID] [--storage cas|tmpfs]");
        Console.Error.WriteLine("compare [--scale small|medium|large|pilot|all|intermediate|dense|wide|deep] [--case ID] [--storage cas|tmpfs] --out FILE");
        Console.Error.WriteLine("report --input FILE --out FILE [--baseline FILE]");
        return 2;
    }
}
