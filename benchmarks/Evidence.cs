using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Lokad.UnixTools.Benchmarks;

internal sealed record Machine(string Os, string Cpu, string Affinity, string Sdk, string Runtime,
    string Revision, bool Dirty, string Build, Dictionary<string, string> References)
{
    internal static async Task<Machine> IdentifyAsync()
    {
        var tools = new Dictionary<string, string>();
        foreach (var name in new[] { "env", "bash", "wc", "tail", "grep", "sed", "rg", "cut", "cat", "sort",
                     "uniq", "head", "gzip", "cp", "join", "paste", "cmp", "diff", "comm", "split", "mv", "find", "ls", "du", "tar" })
        {
            var path = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
                .Select(p => Path.Combine(p, name)).FirstOrDefault(File.Exists);
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (path != null && home.Length != 0 && path.StartsWith(home + "/", StringComparison.Ordinal))
                path = "$HOME" + path[home.Length..];
            tools[name] = path == null ? "missing" : path + " " + (await RunAsync(name, "--version")).Split('\n')[0];
        }
        var build = typeof(Machine).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
        return new(RuntimeInformation.OSDescription,
            File.ReadLines("/proc/cpuinfo").FirstOrDefault(s => s.StartsWith("model name", StringComparison.Ordinal))?.Split(':').Last().Trim()
                ?? RuntimeInformation.ProcessArchitecture.ToString(),
            File.ReadLines("/proc/self/status").First(s => s.StartsWith("Cpus_allowed_list", StringComparison.Ordinal)).Split(':').Last().Trim(),
            await RunAsync("dotnet", "--version"), RuntimeInformation.FrameworkDescription,
            await RunAsync("git", "rev-parse", "HEAD"), (await RunAsync("git", "status", "--porcelain")).Length != 0,
            build?.InformationalVersion ?? "unknown", tools);

        static async Task<string> RunAsync(string name, params string[] arguments)
        {
            var info = Redirect(name);
            foreach (var arg in arguments)
                info.ArgumentList.Add(arg);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var result = await Linux.CaptureAsync(info, timeout.Token);
            return result.Status == 0 ? Encoding.UTF8.GetString(result.Stdout.Span).Trim() : "unavailable";
        }
    }

    internal static ProcessStartInfo Redirect(string executable) => new(executable)
    {
        UseShellExecute = false,
        RedirectStandardInput = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true
    };
}

internal sealed record Evidence(int Protocol, DateTimeOffset Started, Machine Machine, string Policy, List<Trial> Trials)
{
    // Protocol 3 evidence predating the control always used CAS.
    [JsonConverter(typeof(JsonStringEnumConverter<OutputStorage>))]
    public OutputStorage Storage { get; init; } = OutputStorage.Cas;

    internal const int Version = 3;
    internal const string Configuration = "Release, warm registry and Lokad.Bash, PCRE.NET examples, 6 GiB admission, " +
        "768 MiB stdout, Linux CLI on tmpfs, LC_ALL=C, TZ=UTC";
    internal static JsonSerializerOptions Json { get; } = new() { IncludeFields = true };

    internal void Save(string file)
    {
        var path = Path.GetFullPath(file);
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
        var temporary = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(this, Json));
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    // A worker has no concurrent test runner or sibling workloads. Its allocations include async continuations.
    internal static async Task<Trial> LaunchAsync(Workload job, Scale scale, OutputStorage storage)
    {
        var start = Machine.Redirect("dotnet");
        start.ArgumentList.Add(typeof(Evidence).Assembly.Location);
        start.ArgumentList.Add("worker");
        start.ArgumentList.Add(job.Id);
        start.ArgumentList.Add(scale.Name);
        start.ArgumentList.Add(storage.ToString().ToLowerInvariant());
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        try
        {
            var result = await Linux.CaptureAsync(start, limit.Token);
            if (result.Status != 0)
                throw new InvalidDataException($"Worker exit {result.Status}: {Encoding.UTF8.GetString(result.Stderr.Span)}");
            return JsonSerializer.Deserialize<Trial>(result.Stdout.Span, Json)
                ?? throw new InvalidDataException("Worker returned no observations.");
        }
        catch (Exception ex)
        {
            return new Trial(job.Id, scale.Name, job.Command.Display) { Failure = ex.ToString() };
        }
    }
}
