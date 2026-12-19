using System.Diagnostics;
using NovaIvr.Engine;

namespace NovaIvr.Engine.Tests;

public sealed class GracefulStopTests
{
    private sealed class FakeTimeProvider : TimeProvider
    {
        private readonly object _sync = new();
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        private long _ticks = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).Ticks;
        private readonly List<FakeTimer> _timers = new();

        public override DateTimeOffset GetUtcNow() { lock (_sync) { return _now; } }
        public override long GetTimestamp() { lock (_sync) { return (long)(_ticks * (double)Stopwatch.Frequency / TimeSpan.TicksPerSecond); } }
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new FakeTimer(this, callback, state, dueTime, period);
            lock (_sync) { _timers.Add(timer); timer.Due = _now + dueTime; }
            timer.ScheduleIfNeeded();
            return timer;
        }

        public void Advance(TimeSpan by)
        {
            var callbacks = new List<Action>();
            lock (_sync)
            {
                var target = _now + by;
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
                        var cb = t.Callback; var st = t.State;
                        callbacks.Add(() => cb(st));
                    }
                    if (_now >= target) break;
                }
                _now = target;
                _ticks = target.Ticks;
            }
            foreach (var cb in callbacks) cb();
        }

        private void Cancel(FakeTimer timer) { lock (_sync) { timer.Cancelled = true; } }
        private sealed class FakeTimer : ITimer
        {
            private readonly FakeTimeProvider _owner;
            public TimerCallback Callback { get; }
            public object? State { get; }
            public TimeSpan Period { get; }
            public DateTimeOffset Due { get; set; }
            public bool Cancelled { get; set; }
            public FakeTimer(FakeTimeProvider owner, TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            { _owner = owner; Callback = callback; State = state; Period = period; }
            public void ScheduleIfNeeded() { }
            public bool Change(TimeSpan dueTime, TimeSpan period) { _owner.Cancel(this); return true; }
            public void Dispose() => _owner.Cancel(this);
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }

    [Fact]
    public async Task ReturnsAtOnceWhenZeroCalls()
    {
        var time = new FakeTimeProvider();
        // To assert no delay, check elapsed time stays 0.
        var start = time.GetUtcNow();
        await GracefulStop.WaitAsync(() => 0, 5, time, CancellationToken.None);
        Assert.Equal(start, time.GetUtcNow());
    }

    [Fact]
    public async Task WaitsAndReturnsWhenCountReachesZeroBeforeLimit()
    {
        var time = new FakeTimeProvider();
        var calls = 0;
        Func<int> active = () => { calls++; return calls >= 3 ? 0 : 2; };
        var task = GracefulStop.WaitAsync(active, 5, time, CancellationToken.None);
        time.Advance(TimeSpan.FromMilliseconds(100));
        await Task.Yield();
        time.Advance(TimeSpan.FromMilliseconds(100));
        await Task.Yield();
        await task;
        Assert.True(calls >= 3);
    }

    [Fact]
    public async Task ReturnsAtLimitWithCallsStillRunning()
    {
        var time = new FakeTimeProvider();
        var task = GracefulStop.WaitAsync(() => 5, 1, time, CancellationToken.None);
        time.Advance(TimeSpan.FromSeconds(2));
        await task;
        // ensure returned; no exception
    }

    [Fact]
    public async Task WaitZeroDoesNotWait()
    {
        var time = new FakeTimeProvider();
        var start = time.GetUtcNow();
        await GracefulStop.WaitAsync(() => 5, 0, time, CancellationToken.None);
        Assert.Equal(start, time.GetUtcNow());
    }

    [Fact]
    public async Task CancellationThrows()
    {
        var time = new FakeTimeProvider();
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await GracefulStop.WaitAsync(() => 5, 5, time, cts.Token));
    }
}