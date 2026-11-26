namespace Lokad.UnixTools.Tests;

/// <summary>A manually advanced timer clock for execution supervision tests.</summary>
internal sealed class ShellTestClock : TimeProvider
{
    private readonly Lock _gate = new();
    private readonly List<TestTimer> _timers = [];
    private long _ticks;
    public int TimersCreated => _timers.Count;
    public int TimerChanges { get; private set; }
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => Interlocked.Read(ref _ticks);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new TestTimer(this, callback, state);
        lock (_gate)
        {
            _timers.Add(timer);
            timer.Change(dueTime, period);
        }
        return timer;
    }

    public void Advance(TimeSpan duration)
    {
        var target = GetTimestamp() + duration.Ticks;
        while (true)
        {
            TestTimer? next;
            lock (_gate)
            {
                next = _timers.Where(timer => timer.Due <= target).MinBy(timer => timer.Due);
                if (next is null)
                {
                    _ticks = target;
                    return;
                }
                _ticks = Math.Max(_ticks, next.Due);
                next.Due = next.Period == long.MaxValue ? long.MaxValue : _ticks + next.Period;
            }
            next.Callback(next.State);
        }
    }

    public void ElapseWithoutCallbacks(TimeSpan duration)
    {
        lock (_gate)
            _ticks += duration.Ticks;
    }

    public void FireNextEarly(TimeSpan early)
    {
        TestTimer timer;
        lock (_gate)
        {
            timer = _timers.MinBy(timer => timer.Due) ?? throw new InvalidOperationException("No pending timer.");
            _ticks = timer.Due - early.Ticks;
            timer.Due = timer.Period == long.MaxValue ? long.MaxValue : timer.Due + timer.Period;
        }
        timer.Callback(timer.State);
    }

    private sealed class TestTimer(ShellTestClock clock, TimerCallback callback, object? state) : ITimer
    {
        private bool _disposed;
        public TimerCallback Callback { get; } = callback;
        public object? State { get; } = state;
        public long Due { get; set; } = long.MaxValue;
        public long Period { get; set; } = long.MaxValue;

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (clock._gate)
            {
                clock.TimerChanges++;
                if (_disposed)
                    return false;
                Due = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : clock._ticks + dueTime.Ticks;
                Period = period == Timeout.InfiniteTimeSpan ? long.MaxValue : period.Ticks;
                return true;
            }
        }

        public void Dispose()
        {
            lock (clock._gate)
            {
                _disposed = true;
                Due = long.MaxValue;
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
