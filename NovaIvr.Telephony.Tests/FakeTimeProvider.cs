using System.Threading;

namespace NovaIvr.Telephony.Tests;

/// <summary>A controllable time provider for tests. Call <see cref="Advance"/> to fire due timers.</summary>
internal sealed class FakeTimeProvider : TimeProvider
{
    private readonly object _sync = new();
    private DateTimeOffset _now;
    private long _ticks;
    private readonly List<FakeTimer> _timers = new();

    public FakeTimeProvider(DateTimeOffset? start = null)
    {
        _now = start ?? new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        _ticks = _now.Ticks;
    }

    public override DateTimeOffset GetUtcNow()
    {
        lock (_sync) { return _now; }
    }

    public override long GetTimestamp()
    {
        lock (_sync) { return (long)(_ticks * (double)global::System.Diagnostics.Stopwatch.Frequency / TimeSpan.TicksPerSecond); }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new FakeTimer(this, callback, state, dueTime, period);
        lock (_sync)
        {
            _timers.Add(timer);
            timer.Due = _now + dueTime;
        }

        timer.ScheduleIfNeeded();
        return timer;
    }

    public void Advance(TimeSpan by)
    {
        var callbacks = new List<Action>();
        lock (_sync)
        {
            var target = _now + by;
            var startTicks = _ticks;
            while (true)
            {
                FakeTimer? next = null;
                foreach (var t in _timers)
                {
                    if (t.Cancelled) continue;
                    if (t.Due > target) continue;
                    if (next is null || t.Due < next.Due) next = t;
                }

                if (next is null) break;

                _now = next.Due;
                foreach (var t in _timers.ToArray())
                {
                    if (t.Cancelled) continue;
                    if (t.Due != next.Due) continue;
                    t.Cancelled = true;
                    var cb = t.Callback;
                    var st = t.State;
                    callbacks.Add(() => cb(st));
                }

                if (_now >= target) break;
            }

            _now = target;
            _ticks = target.Ticks;
        }

        foreach (var cb in callbacks) cb();
    }

    private void Cancel(FakeTimer timer)
    {
        lock (_sync) { timer.Cancelled = true; }
    }

    private sealed class FakeTimer : ITimer
    {
        private readonly FakeTimeProvider _owner;
        public TimerCallback Callback { get; }
        public object? State { get; }
        public TimeSpan Period { get; }
        public DateTimeOffset Due { get; set; }
        public bool Cancelled { get; set; }

        public FakeTimer(FakeTimeProvider owner, TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _owner = owner;
            Callback = callback;
            State = state;
            Period = period;
        }

        public void ScheduleIfNeeded() { }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            _owner.Cancel(this);
            return true;
        }

        public void Dispose() => _owner.Cancel(this);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
