using IShellTiming = Lokad.Bash.IShellTiming;
using ShellTimingSnapshot = Lokad.Bash.ShellTimingSnapshot;
using System;
using System.Runtime.InteropServices;
using System.Threading;
using Lokad.UnixTools.Hosting;

namespace Lokad.UnixTools;

/// <summary>
/// Attributes thread CPU time to flowing shell execution contexts on Windows and 64-bit Linux.
/// Unrelated requests, runtime worker threads and remote servers are not charged to the shell.
/// Native child processes and work that suppresses execution-context flow are also excluded.
/// Hosts launching native processes must supply accounting that includes their children.
/// </summary>
public sealed class ShellTiming(TimeProvider clock) : IShellTiming
{
    public static IShellTiming System { get; } = new ShellTiming(TimeProvider.System);

    private static readonly AsyncLocal<Scope?> Current = new(change => SwitchThread(change.CurrentValue));
    [ThreadStatic] private static Scope? _threadScope;
    [ThreadStatic] private static CpuTime _threadStarted;

    /// <inheritdoc />
    public IDisposable BeginEvaluation()
    {
        var scope = new Scope(Current.Value);
        Current.Value = scope;
        return scope;
    }

    /// <inheritdoc />
    public ShellTimingSnapshot Read()
    {
        if (!OperatingSystem.IsWindows() && !(OperatingSystem.IsLinux() && Environment.Is64BitProcess))
            throw new PlatformNotSupportedException("Shell CPU timing requires Windows or 64-bit Linux.");

        var scope = Current.Value ?? throw new InvalidOperationException("No shell timing evaluation is active.");
        Volatile.Write(ref scope.Enabled, true);
        SwitchThread(scope);
        if (Volatile.Read(ref scope.Failed))
            throw new InvalidOperationException("Could not read thread CPU time.");

        return new ShellTimingSnapshot(clock.GetElapsedTime(0, clock.GetTimestamp()),
            TimeSpan.FromTicks(Interlocked.Read(ref scope.UserTicks)),
            TimeSpan.FromTicks(Interlocked.Read(ref scope.SystemTicks)));
    }

    private static void SwitchThread(Scope? next)
    {
        // Context changes must never throw: exceptions in an AsyncLocal callback terminate
        // the process. Record native failures and report them from the next explicit read.
        var collecting = next?.IsCollecting == true;
        if (_threadScope is null && !collecting)
            return;

        var success = TryReadCpu(out var now);
        for (var scope = _threadScope; scope is not null; scope = scope.Parent)
        {
            if (!success)
                Volatile.Write(ref scope.Failed, true);
            else
            {
                Interlocked.Add(ref scope.UserTicks, Math.Max(0, now.User - _threadStarted.User));
                Interlocked.Add(ref scope.SystemTicks, Math.Max(0, now.System - _threadStarted.System));
            }
        }
        _threadScope = collecting ? next : null;
        _threadStarted = now;
        if (!success && next is not null)
            Volatile.Write(ref next.Failed, true);

        static bool TryReadCpu(out CpuTime time)
        {
            if (OperatingSystem.IsWindows())
            {
                // -2 is the current-thread pseudo handle; FILETIME durations are .NET ticks.
                var success = GetThreadTimes(new IntPtr(-2), out _, out _, out var system, out var user);
                time = new CpuTime(user, system);
                return success;
            }

            var result = GetResourceUsage(1, out var usage); // Linux RUSAGE_THREAD, not RUSAGE_SELF.
            time = new CpuTime(usage.UserSeconds * TimeSpan.TicksPerSecond + usage.UserMicroseconds * 10,
                usage.SystemSeconds * TimeSpan.TicksPerSecond + usage.SystemMicroseconds * 10);
            return result == 0;
        }
    }

    private sealed class Scope(Scope? parent) : IDisposable
    {
        public Scope? Parent { get; } = parent;
        public bool Enabled;
        public bool Failed;
        public long UserTicks;
        public long SystemTicks;
        public bool IsCollecting => Volatile.Read(ref Enabled) || Parent?.IsCollecting == true;

        public void Dispose() => Current.Value = Parent;
    }

    private readonly record struct CpuTime(long User, long System);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetThreadTimes(IntPtr thread, out long creation, out long exit, out long system, out long user);

    [DllImport("libc", EntryPoint = "getrusage", SetLastError = true)]
    private static extern int GetResourceUsage(int who, out ResourceUsage usage);

    // Linux's 64-bit rusage contains two timevals followed by fourteen longs.
    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct ResourceUsage
    {
        [FieldOffset(0)] public long UserSeconds;
        [FieldOffset(8)] public long UserMicroseconds;
        [FieldOffset(16)] public long SystemSeconds;
        [FieldOffset(24)] public long SystemMicroseconds;
    }
}
