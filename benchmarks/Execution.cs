using System.Diagnostics;
using Lokad.ContentAddr.Memory;
using Lokad.UnixTools.Examples;
using Lokad.UnixTools.Hosting;
using Lokad.UnixTools.Hosting.Commands;
using Lokad.UnixTools.Hosting.Files;
using Lokad.UnixTools.Hosting.Memory;
using Lokad.UnixTools.Tools;

namespace Lokad.UnixTools.Benchmarks;

internal sealed record Measurement(Outcome Result, double Milliseconds, long Allocated, long Peak);

/// <summary>One read-only native workspace per case. Writes always get a new workspace on both sides.</summary>
internal sealed class Execution(Workload job, Fixture fixture) : IDisposable
{
    private static readonly UnixToolRegistry Registry = UnixToolRegistry.CreateAll(UnixToolOptions.Default
        .WithRegexEngine(PcreNetUnixRegexEngine.Instance)
        .WithSearchRegexEngine(PcreNetSearchRegexEngine.Instance));
    private static readonly ShellToolRegistry Tools = ShellToolRegistry.Empty.WithCustomTools(
        Registry.Factories.ToDictionary(pair => pair.Key,
            pair => new Func<BasicShellHost, CommandInvocation, IShellTool>((_, command) => pair.Value(command))));
    private readonly Workspace? _shared = job.Output == Output.Files ? null : new Workspace(fixture);
    private readonly ShellValue[] _arguments = job.Command is Command.Tool tool
        ? Array.ConvertAll(tool.Arguments, ShellValue.FromText) : [];

    public void Dispose() => _shared?.Dispose();

    internal async Task<Measurement> NativeAsync(bool inspectInputs)
    {
        using var workspace = _shared == null ? new Workspace(fixture) : null;
        var root = (_shared ?? workspace ?? throw new InvalidOperationException()).Root;
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var native = await Linux.RunAsync(job.Command, root, deadline.Token);
        var effects = workspace != null || inspectInputs ? Effects.Native(root, fixture) : Effects.None;
        var result = Outcome.Capture(native.Status, native.Stdout.Span, native.Stderr.Span, false, effects);
        return new Measurement(result, native.Milliseconds, 0, 0);
    }

    internal Task<Measurement> ManagedAsync() => ManagedAsync(null);

    internal async Task<Measurement> ManagedAsync(HostCounters? counters)
    {
        var governor = new MemoryGovernor(6L << 30);
        var host = new BasicShellHost(fixture.Source, Tools, new MemoryStore(),
            new ShellCaptureLimits(768 << 20, 1 << 20), governor) { Counters = counters };
        Measurement measured;
        await using (host)
            measured = await ExecuteAsync(host, governor);
        if (governor.ReservedBytes != 0)
            throw new InvalidDataException($"Host retained {governor.ReservedBytes} bytes after disposal.");
        return measured;
    }

    private async Task<Measurement> ExecuteAsync(BasicShellHost host, MemoryGovernor governor)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var token = deadline.Token;
        var before = GC.GetTotalAllocatedBytes(precise: true);
        var start = Stopwatch.GetTimestamp();
        int status;
        if (job.Command is Command.Pipeline pipeline)
        {
            status = (await host.RunAsync("set -o pipefail\n" + pipeline.Script, token)).ExitCode;
        }
        else
        {
            var direct = (Command.Tool)job.Command;
            var invocation = new CommandInvocation(direct.Name, _arguments, ShellPath.Root, [], null, null, null);
            status = await Registry.Factories[direct.Name](invocation).ExecuteAsync(host, token);
        }
        var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        var allocated = GC.GetTotalAllocatedBytes(precise: true) - before;
        var peak = governor.PeakBytes;
        token.ThrowIfCancellationRequested();
        if (host.RegisteredDescriptors.Count != 3 || host.RegisteredDescriptors.Any(d => d.Id is < 0 or > 2))
            throw new InvalidDataException("Command left unexpected descriptors registered.");
        var effects = await Effects.ManagedAsync(host, fixture);
        var result = Outcome.Capture(status, host.StandardOutput.Content.Span, host.StandardError.Content.Span,
            host.StandardOutput.IsTruncated || host.StandardError.IsTruncated, effects);
        return new Measurement(result, ms, allocated, peak);
    }

    internal async Task<Outcome> VerifyAsync()
    {
        var expected = (await NativeAsync(inspectInputs: true)).Result;
        if (expected.Exit != job.ExitCode || job.Output == Output.Text && expected.Effects != Effects.None)
            throw new InvalidDataException($"Unexpected Linux outcome {expected}");
        var actual = (await ManagedAsync()).Result;
        if (expected.Difference(actual) is { } problem)
            throw new InvalidDataException(problem);
        return expected;
    }
}
