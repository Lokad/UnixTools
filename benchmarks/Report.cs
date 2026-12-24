using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Lokad.UnixTools.Benchmarks;

internal static class Report
{
    private const double MiB = 1024 * 1024;
    private static string Number(double n) => n.ToString("0.###", CultureInfo.InvariantCulture);
    private static string Percent(double fraction) => Number(100 * fraction) + "%";

    internal static int Write(string input, string output, string? baseline)
    {
        static Evidence Load(string file) => JsonSerializer.Deserialize<Evidence>(File.ReadAllBytes(file), Evidence.Json)
            ?? throw new InvalidDataException($"Missing evidence in {file}");

        try
        {
            var text = Render(Load(input), baseline == null ? null : Load(baseline));
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)) ?? ".");
            File.WriteAllText(output, text);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
    }

    private sealed record Row(Trial Trial, Statistics Stats, Volume Input, Outcome Result, HostCounters Operations);

    private static Dictionary<(string Scale, string Id), Row> Validate(Evidence run)
    {
        if (run.Protocol != Evidence.Version || run.Trials.Count == 0)
            throw new InvalidDataException("Unknown protocol or empty run.");
        var rows = new Dictionary<(string, string), Row>();
        foreach (var attempts in run.Trials.GroupBy(t => (t.Scale, t.Id)))
        {
            var last = attempts.Last();
            if (attempts.Count() > 1)
            {
                var first = attempts.First();
                if (attempts.Count() != 2 || first.Failure != null || !Read(first).Stats.Noisy ||
                    first.Command != last.Command || (last.Failure == null && !SameJob(first, last)))
                    throw new InvalidDataException($"Incompatible repeat for {first.Id}");
            }
            if (last.Failure == null)
                rows.Add(attempts.Key, Read(last));
        }
        return rows;

        static Row Read(Trial trial)
        {
            if (trial.Input is not { Files: > 0, Rows: >= 0, Members: >= 0, ExpandedBytes: > 0 } ||
                trial.Operations == null || trial.Reference == null || trial.Managed != trial.Reference || trial.Warmups < 5 ||
                trial.ManagedBatch is < 1 or > 8 || trial.LinuxBatch is < 1 or > 8)
                throw new InvalidDataException($"Missing verification or measurements for {trial.Id}");
            return new(trial, Statistics.From(trial.Pairs), trial.Input, trial.Reference, trial.Operations);
        }
    }

    private static bool SameJob(Trial one, Trial two) =>
        one.Command == two.Command && one.Input == two.Input && one.Reference == two.Reference;

    internal static string Render(Evidence run, Evidence? baseline)
    {
        var rows = Validate(run);
        var previous = baseline == null ? null : Validate(baseline);
        var machine = run.Machine;
        if (baseline != null && previous != null)
        {
            var old = baseline.Machine;
            if (run.Storage != baseline.Storage || run.Policy != baseline.Policy || machine.Os != old.Os || machine.Cpu != old.Cpu ||
                machine.Runtime != old.Runtime || machine.Sdk != old.Sdk || machine.Affinity != old.Affinity ||
                !machine.References.OrderBy(p => p.Key, StringComparer.Ordinal)
                    .SequenceEqual(old.References.OrderBy(p => p.Key, StringComparer.Ordinal)) ||
                !Failures(run).SetEquals(Failures(baseline)) ||
                rows.Count != previous.Count || rows.Any(p => !previous.TryGetValue(p.Key, out var other) ||
                    !SameJob(p.Value.Trial, other.Trial)))
                throw new InvalidDataException("Workloads, fixtures, output, environment or timing policy differ.");

            static HashSet<(string, string, string, Volume?, Outcome?)> Failures(Evidence evidence) =>
                evidence.Trials.Where(t => t.Failure != null)
                    .Select(t => (t.Scale, t.Id, t.Command, t.Input, t.Reference)).ToHashSet();
        }

        var text = new StringBuilder();
        void Line(string line) => text.Append(line).Append('\n');
        Line($"# UnixTools on {machine.Runtime}");
        Line("");
        Line(FormattableString.Invariant($"Measured {run.Started:yyyy-MM-dd HH:mm} UTC at `{machine.Revision}`") +
            (machine.Dirty ? " with local edits." : "."));
        Line($"{machine.Os}, SDK {machine.Sdk}, {machine.Cpu}, CPUs {machine.Affinity}.");
        Line(run.Policy + ".");
        Line(run.Storage == OutputStorage.Cas
            ? "Managed file outputs use the content-addressed store (CAS)."
            : "Managed file outputs use ordinary tmpfs files for diagnosis. Inputs and metadata still use the host tree.");
        if (baseline != null)
            Line($"Change compares managed elapsed time with `{baseline.Machine.Revision}`. Positive values indicate more time.");
        Line("");
        Line("Rows are ordered by extra milliseconds over Linux. The ratio divides managed time by Linux time. " +
            "Spread shows the interquartile range divided by the median for UnixTools and Linux. " +
            "An inconclusive row exceeded 15% spread on at least one side. Raw observations retain both attempts.");
        Line("");
        Line("Allocation includes the host. Peak measures admitted memory. Rates use expanded input bytes, files or archive members. " +
            "Each timed job has 15 alternating pairs. Native timings include process startup. " +
            "Flags identify ratios over 3× and allocations over the expanded input size.");
        foreach (var group in rows.Values.GroupBy(r => r.Trial.Scale))
        {
            Line("");
            Line($"## {group.Key}");
            Line("");
            Line("| Job | Input MiB | UnixTools ms | Linux ms | Extra ms | Ratio | Alloc MiB | Peak MiB | Rate | Alloc per unit | Spread | Notes |");
            Line("| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | --- |");
            foreach (var (trial, stats, volume, _, _) in group.OrderBy(row => row.Stats.Noisy).ThenByDescending(row => row.Stats.Gap))
            {
                var notes = new List<string>();
                if (stats.Noisy) notes.Add("inconclusive");
                else if (stats.Ratio > 3) notes.Add("slow");
                if (stats.Allocated > volume.ExpandedBytes) notes.Add("allocation");
                if (previous != null)
                {
                    var before = previous[(trial.Scale, trial.Id)].Stats;
                    notes.Add(stats.Noisy || before.Noisy ? "change uncertain" :
                        "change " + Percent(stats.Managed.Median / before.Managed.Median - 1));
                }
                var perSecond = 1000 / stats.Managed.Median;
                var items = volume.Members > 0 ? volume.Members : volume.Files;
                var unit = volume.Members > 0 ? "member" : "file";
                var rate = volume.Rows > 0 ? Number(volume.ExpandedBytes / MiB * perSecond) + " MiB/s"
                    : Number(items * perSecond) + $" {unit}s/s";
                var allocation = volume.Rows > 0 ? Number(stats.Allocated / volume.Rows) + " B/row"
                    : Number(stats.Allocated / items) + $" B/{unit}";
                var gap = stats.Noisy ? "— | —" : $"{Number(stats.Gap)} | {Number(stats.Ratio)}×";
                Line($"| {trial.Id} | {Number(volume.Bytes / MiB)} | {Number(stats.Managed.Median)} | " +
                    $"{Number(stats.Linux.Median)} | {gap} | {Number(stats.Allocated / MiB)} | {Number(stats.Peak / MiB)} | " +
                    $"{rate} | {allocation} | {Percent(stats.Managed.Spread)} / {Percent(stats.Linux.Spread)} | {string.Join(", ", notes)} |");
            }

            Line("");
            Line("<details><summary>Workload sizes and host operations</summary>");
            Line("");
            Line("Sizes are bytes. Output counts decoded content for gzip and member content for tar. " +
                "Encoded sizes show UnixTools / Linux. The untimed host pass counts calls and bytes written to pipes.");
            Line("");
            Line("| Job | Input | Expanded | Rows | Files | Members | Matches | Stdout | File changes | Encoded | Reads | Writes | Pipe bytes | Opens | Metadata | Listings |");
            Line("| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |");
            foreach (var (trial, _, input, result, ops) in group.OrderBy(row => row.Trial.Id, StringComparer.Ordinal))
            {
                var encoded = trial.LinuxEncoded == 0 && trial.ManagedEncoded == 0 ? "—"
                    : $"{trial.ManagedEncoded} / {trial.LinuxEncoded}";
                Line($"| {trial.Id} | {input.Bytes} | {input.ExpandedBytes} | {input.Rows} | {input.Files} | {input.Members} | " +
                    $"{input.Matches} | {result.Stdout.Length} | {result.Effects.Length} | {encoded} | {ops.Reads} | {ops.Writes} | " +
                    $"{ops.PipeWriteBytes} | {ops.Opens} | {ops.MetadataCalls} | {ops.ListingCalls} |");
            }
            Line("");
            Line("</details>");
        }

        if (run.Trials.Any(t => t.Failure != null))
        {
            Line("");
            Line("## Failed jobs");
            foreach (var trial in run.Trials.Where(t => t.Failure != null))
            {
                Line("");
                Line($"Failed {trial.Scale}/{trial.Id} after {trial.Pairs.Count} pairs. {trial.Failure?.Split('\n')[0]}");
            }
        }
        Line("");
        Line("## Commands");
        Line("");
        Line("| Job | Invocation |");
        Line("| --- | --- |");
        foreach (var (id, command) in run.Trials.Select(t => (t.Id, t.Command)).Distinct().OrderBy(j => j.Id, StringComparer.Ordinal))
            Line($"| {id} | `{command.Replace("|", "\\|")}` |");
        return text.ToString();
    }
}
