using System.IO;
using NovaIvr.Data;
using NovaIvr.Engine;
using NovaIvr.Telephony;
using NovaIvr.Workflow;

namespace NovaIvr.Engine.Tests;

public sealed class EngineHotReloadLoopTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"nova-ivr-hotreload-loop-{Guid.NewGuid():N}");
    private readonly string _logDir;

    public EngineHotReloadLoopTests()
    {
        Directory.CreateDirectory(_root);
        _logDir = Path.Combine(_root, "logs");
        Directory.CreateDirectory(_logDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private static string V1Json => "{\"schemaVersion\":1,\"name\":\"main\",\"startStepId\":\"end\",\"steps\":[{\"id\":\"end\",\"type\":\"HangUp\",\"settings\":{},\"next\":{}}]}";

    private EngineConfiguration DbConfig(int reloadSeconds = 1) => new EngineConfiguration
    {
        Sip = new NovaIvr.Telephony.SipTestSettings { AudioFolder = _root },
        WorkflowSource = "Database",
        WorkflowName = "main",
        WorkflowReloadSeconds = reloadSeconds,
    };

    private static PublishedWorkflow MakePublished(string json, int version) =>
        new(1, 1, version, json, DateTime.UtcNow, null, null);

    private string ReadLog()
    {
        var files = Directory.GetFiles(_logDir, "nova-ivr-engine-*.log");
        if (files.Length == 0) return "";
        using var s = new FileStream(files.OrderBy(f => f).Last(), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        private readonly object _sync = new();
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        private long _ticks = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).Ticks;
        private readonly List<FakeTimer> _timers = new();

        public override DateTimeOffset GetUtcNow() { lock (_sync) { return _now; } }
        public override long GetTimestamp() { lock (_sync) { return (long)(_ticks * (double)global::System.Diagnostics.Stopwatch.Frequency / TimeSpan.TicksPerSecond); } }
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
    public async Task ReloadLoop_UnexpectedException_KeepsRunningAndRecovers()
    {
        var store = new FakeWorkflowStore { Exists = true, SchemaOk = true, Published = MakePublished(V1Json, 1) };
        var holder = new EngineWorkflowHolder(new EngineWorkflowSnapshot(WorkflowParser.Parse(V1Json), new EnginePublishedWorkflow(1, 1)));
        using var log = new SipLog(_logDir, "Information", new SipLogOptions { FilePrefix = "nova-ivr-engine-" });
        var time = new FakeTimeProvider();
        var reloader = new EngineWorkflowReloader("main", DbConfig(1), store, holder, log, time, 1);

        using var cts = new CancellationTokenSource();
        var task = reloader.RunAsync(cts.Token);

        // one poll throws an unexpected (non-database) exception
        store.ThrowOnAccess = new InvalidOperationException("boom unexpected");
        time.Advance(TimeSpan.FromSeconds(1));
        await Task.Delay(50);
        Assert.False(task.IsCompleted);
        var text1 = ReadLog();
        var errLines = text1.Split('\n').Count(l => l.Contains("reload poll failed", StringComparison.Ordinal));
        Assert.Equal(1, errLines);
        Assert.Contains("InvalidOperationException", text1);
        Assert.Contains("boom unexpected", text1);

        // same failure repeats: no new identical line
        time.Advance(TimeSpan.FromSeconds(1));
        await Task.Delay(50);
        var text2 = ReadLog();
        var errLines2 = text2.Split('\n').Count(l => l.Contains("reload poll failed", StringComparison.Ordinal));
        Assert.Equal(1, errLines2);

        // later poll succeeds with a new version and activates it
        store.ThrowOnAccess = null;
        store.Published = MakePublished(V1Json, 2);
        time.Advance(TimeSpan.FromSeconds(1));
        await Task.Delay(50);
        Assert.Equal(2, holder.Current.Published!.VersionNumber);

        var text3 = ReadLog();
        var recoveryLines = text3.Split('\n').Count(l => l.Contains("reload recovered", StringComparison.Ordinal));
        Assert.Equal(1, recoveryLines);

        cts.Cancel();
        time.Advance(TimeSpan.FromSeconds(1));
        await task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(task.IsCompleted);
    }
}
