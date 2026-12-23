namespace Lokad.UnixTools.Benchmarks;

internal static class Driver
{
    internal static async Task<int> RunAsync(string[] args)
    {
        if (!OperatingSystem.IsLinux())
        {
            Console.Error.WriteLine("The reference comparison requires Linux.");
            return 2;
        }
        if (args.Length % 2 == 0 || args[0] != "verify")
            return Usage();
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 1; i < args.Length; i += 2)
            if (args[i] is not ("--scale" or "--case") || !options.TryAdd(args[i], args[i + 1]))
                return Usage();
        var size = options.GetValueOrDefault("--scale", "small");
        var scales = size == "all" ? Scale.Standard : Scale.Standard.Append(Scale.Pilot).Where(s => s.Name == size).ToArray();
        var jobs = Catalog.Jobs.Where(j => !options.TryGetValue("--case", out var id) || j.Id == id).ToArray();
        if (scales.Count == 0 || jobs.Length == 0)
            return Usage();

        var errors = 0;
        foreach (var scale in scales)
        {
            var fixtures = new Fixtures(scale);
            foreach (var job in jobs)
            {
                try
                {
                    var fixture = fixtures.Create(job.Input);
                    using var execution = new Execution(job, fixture);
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

    private static int Usage()
    {
        Console.Error.WriteLine("verify [--scale small|medium|large|pilot|all] [--case ID]");
        return 2;
    }
}
