using System.Diagnostics;

namespace Lokad.UnixTools.Benchmarks;

internal sealed class Workspace : IDisposable
{
    internal string Root { get; }

    internal Workspace()
    {
        if (!OperatingSystem.IsLinux()) throw new PlatformNotSupportedException("Linux reference tools required.");
        Root = Directory.CreateDirectory(Path.Combine("/dev/shm", $"unixtools-{Guid.NewGuid():N}"),
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute).FullName;
    }

    internal Workspace(Fixture fixture) : this()
    {
        try { fixture.Populate(Root); }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose() => Directory.Delete(Root, recursive: true);
}

internal sealed record ProcessResult(int Status, double Milliseconds, ReadOnlyMemory<byte> Stdout, ReadOnlyMemory<byte> Stderr);

internal static class Linux
{
    internal static async Task<ProcessResult> RunAsync(Command command, string directory, CancellationToken token)
    {
        var tool = command switch
        {
            Command.Tool direct => direct,
            Command.Pipeline pipeline => new Command.Tool("env", "--default-signal=PIPE",
                "bash", "--noprofile", "--norc", "-o", "pipefail", "-c", pipeline.Script),
            _ => throw new ArgumentOutOfRangeException(nameof(command))
        };
        var startInfo = new ProcessStartInfo(tool.Name)
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.Environment.Clear();
        startInfo.Environment["PATH"] = Environment.GetEnvironmentVariable("PATH");
        startInfo.Environment["LC_ALL"] = "C";
        startInfo.Environment["TZ"] = "UTC";
        startInfo.Environment["HOME"] = "/nonexistent";
        foreach (var argument in tool.Arguments)
            startInfo.ArgumentList.Add(argument);

        return await CaptureAsync(startInfo, token);
    }

    internal static async Task<ProcessResult> CaptureAsync(ProcessStartInfo startInfo, CancellationToken token)
    {
        using var process = new Process { StartInfo = startInfo };
        using var stdout = new MemoryStream();
        using var stderr = new MemoryStream();
        token.ThrowIfCancellationRequested();
        var start = Stopwatch.GetTimestamp();
        process.Start();
        try
        {
            process.StandardInput.Close();
            var output = process.StandardOutput.BaseStream.CopyToAsync(stdout, token);
            var error = process.StandardError.BaseStream.CopyToAsync(stderr, token);
            await Task.WhenAll(output, error, process.WaitForExitAsync(token));
            var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            return new(process.ExitCode, elapsed, stdout.GetBuffer().AsMemory(0, (int)stdout.Length),
                stderr.GetBuffer().AsMemory(0, (int)stderr.Length));
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
    }
}
