using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using NovaIvr.Data;
using NovaIvr.Workflow;

namespace NovaIvr.Engine.Tests;

public sealed class EngineDatabaseStartWaitTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"nova-ivr-startwait-{Guid.NewGuid():N}");
    private readonly string _audio;
    private readonly string _logs;
    private readonly string _suiteDir;
    private readonly string? _previousConn;
    private readonly string? _previousSuite;

    private const string FakePassword = "P@ssw0rd!StartWait-99";
    private const string FakeConnectionString = $"Server=FakeSqlHost;Database=NovaIvrFake;User Id=sa;Password={FakePassword};Encrypt=True;TrustServerCertificate=False";

    public EngineDatabaseStartWaitTests()
    {
        Directory.CreateDirectory(_root);
        _audio = Path.Combine(_root, "Audio");
        _logs = Path.Combine(_root, "logs");
        _suiteDir = Path.Combine(_root, "suite");
        Directory.CreateDirectory(_audio);
        Directory.CreateDirectory(_suiteDir);
        _previousConn = Environment.GetEnvironmentVariable("NOVAIVR_CONNECTION_STRING");
        _previousSuite = Environment.GetEnvironmentVariable("NOVASUITE_DIR");
        Environment.SetEnvironmentVariable("NOVASUITE_DIR", _suiteDir);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", _previousConn);
        Environment.SetEnvironmentVariable("NOVASUITE_DIR", _previousSuite);
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private static int FreeUdpPort()
    {
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)socket.Client.LocalEndPoint!).Port;
    }

    private string WriteDbSettings(int waitSeconds, string? connectionString = FakeConnectionString)
    {
        Environment.SetEnvironmentVariable("NOVAIVR_CONNECTION_STRING", connectionString);
        var path = Path.Combine(_root, $"settings-{Guid.NewGuid():N}.json");
        var dict = new Dictionary<string, object?>
        {
            ["listenIp"] = "127.0.0.1",
            ["sipPort"] = FreeUdpPort(),
            ["mediaIp"] = "127.0.0.1",
            ["rtpPortStart"] = 20000,
            ["rtpPortEnd"] = 20100,
            ["allowedPeers"] = new[] { "127.0.0.0/8" },
            ["acceptedNumbers"] = new[] { "888" },
            ["audioFolder"] = _audio,
            ["recordingsFolder"] = Path.Combine(_root, "Recordings"),
            ["logLevel"] = "Information",
            ["workflowSource"] = "Database",
            ["workflowName"] = "main",
            ["workflowReloadSeconds"] = 0,
            ["databaseStartWaitSeconds"] = waitSeconds,
        };
        File.WriteAllText(path, JsonSerializer.Serialize(dict));
        return path;
    }

    private static PublishedWorkflow MakePublished() => new(
        1,
        1,
        1,
        "{\"schemaVersion\":1,\"name\":\"main\",\"startStepId\":\"end\",\"steps\":[{\"id\":\"end\",\"type\":\"HangUp\",\"settings\":{},\"next\":{}}]}",
        DateTime.UtcNow,
        null,
        null);

    private static IvrStoreException Sql(int number, string text) =>
        IvrStore.CreateSqlErrorException("FakeSqlHost", "NovaIvrFake", number, text, null, FakePassword, FakeConnectionString);

    private sealed class FakeClock : TimeProvider
    {
        private readonly List<FakeTimer> _timers = new();
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan span)
        {
            var target = _now + span;
            while (true)
            {
                FakeTimer? next = null;
                foreach (var timer in _timers)
                {
                    if (timer.NextDue is DateTimeOffset due && due <= target
                        && (next == null || due < next.NextDue!.Value))
                    {
                        next = timer;
                    }
                }

                if (next == null)
                {
                    break;
                }

                _now = next.NextDue!.Value;
                next.Fire();
            }

            _now = target;
        }

        public double SecondsSince(DateTimeOffset start) => (_now - start).TotalSeconds;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new FakeTimer(this, callback, state, dueTime, period);
            _timers.Add(timer);
            return timer;
        }

        private sealed class FakeTimer : ITimer
        {
            private readonly FakeClock _clock;
            private readonly TimerCallback _callback;
            private readonly object? _state;
            private TimeSpan _period;

            public FakeTimer(FakeClock clock, TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
            {
                _clock = clock;
                _callback = callback;
                _state = state;
                _period = period;
                NextDue = dueTime == Timeout.InfiniteTimeSpan ? null : _clock._now + dueTime;
            }

            public DateTimeOffset? NextDue { get; private set; }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                _period = period;
                NextDue = dueTime == Timeout.InfiniteTimeSpan ? null : _clock._now + dueTime;
                return true;
            }

            public void Fire()
            {
                NextDue = _period > TimeSpan.Zero && _period != Timeout.InfiniteTimeSpan
                    ? _clock._now + _period
                    : null;
                _callback(_state);
            }

            public void Dispose() => NextDue = null;

            public ValueTask DisposeAsync()
            {
                NextDue = null;
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class Harness
    {
        public FakeClock Clock { get; } = new();
        public DateTimeOffset Start { get; }
        public List<TimeSpan> Delays { get; } = new();
        public List<string> LogLines { get; } = new();
        public List<string> Warnings { get; } = new();
        public List<string> Infos { get; } = new();
        public List<string> Errors { get; } = new();
        public List<(double ElapsedSeconds, TimeSpan Slice)> Additional { get; } = new();

        public Harness()
        {
            Start = Clock.GetUtcNow();
        }

        public Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = null!;

        public EngineStartHooks Hooks(string? logDirectory = null, Func<string, IWorkflowStore>? storeFactory = null)
        {
            Delay = (span, _) =>
            {
                Delays.Add(span);
                Clock.Advance(span);
                return Task.CompletedTask;
            };
            return new EngineStartHooks
            {
                StoreFactory = storeFactory,
                TimeProvider = Clock,
                Delay = (span, token) => Delay(span, token),
                LogDirectory = logDirectory,
                LogLine = LogLines.Add,
                EventWarning = Warnings.Add,
                EventInformation = Infos.Add,
                EventError = Errors.Add,
                RequestAdditionalTime = slice =>
                {
                    Additional.Add((Clock.SecondsSince(Start), slice));
                    return true;
                },
            };
        }
    }

    private sealed class ScriptedWorkflowStore : IWorkflowStore
    {
        public Func<string, Exception?>? OnCall { get; set; }
        public Action<string>? BeforeCall { get; set; }
        public bool SchemaOk { get; set; } = true;
        public bool Exists { get; set; } = true;
        public PublishedWorkflow? Published { get; set; }

        private void ThrowIfSet(string method)
        {
            BeforeCall?.Invoke(method);
            var ex = OnCall?.Invoke(method);
            if (ex != null)
            {
                throw ex;
            }
        }

        public Task<bool> HasExpectedSchemaAsync(CancellationToken cancellationToken = default)
        {
            ThrowIfSet(nameof(HasExpectedSchemaAsync));
            return Task.FromResult(SchemaOk);
        }

        public Task<bool> WorkflowExistsByNameAsync(string name, CancellationToken cancellationToken = default)
        {
            ThrowIfSet(nameof(WorkflowExistsByNameAsync));
            return Task.FromResult(Exists);
        }

        public Task<PublishedWorkflow?> GetPublishedByNameAsync(string name, CancellationToken cancellationToken = default)
        {
            ThrowIfSet(nameof(GetPublishedByNameAsync));
            return Task.FromResult(Exists ? Published : null);
        }

        public Task<int?> GetPublishedVersionNumberAsync(string name, CancellationToken cancellationToken = default)
        {
            ThrowIfSet(nameof(GetPublishedVersionNumberAsync));
            return Task.FromResult(Exists ? Published?.VersionNumber : null);
        }

        public Task<bool> IsBlacklistedAsync(string? number, CancellationToken cancellationToken = default)
        {
            ThrowIfSet(nameof(IsBlacklistedAsync));
            return Task.FromResult(false);
        }

        public Task<IReadOnlyList<EntryPoint>> ListEntryPointsAsync(CancellationToken cancellationToken = default)
        {
            ThrowIfSet(nameof(ListEntryPointsAsync));
            return Task.FromResult<IReadOnlyList<EntryPoint>>(Array.Empty<EntryPoint>());
        }
    }

    private static ScriptedWorkflowStore HealthyStore() => new() { Published = MakePublished() };

    private static ScriptedWorkflowStore FailingStore(int sqlNumber = 53, string text = "Server not found") => new()
    {
        OnCall = _ => Sql(sqlNumber, text),
    };

    private static async Task StopAsync(EngineRuntime runtime)
    {
        using var server = runtime.Server;
        await runtime.StopAsync();
    }

    private static async Task<InvalidOperationException> FailAsync(
        string settingsPath, bool isService, CancellationToken token, EngineStartHooks hooks)
    {
        return await Assert.ThrowsAnyAsync<InvalidOperationException>(
            () => EngineRuntime.StartAsync(settingsPath, isService, token, hooks));
    }

    [Fact]
    public async Task ServiceMode_FirstAttemptSucceeds_RequestsAdditionalTimeBeforeFirstStoreCall()
    {
        var harness = new Harness();
        var events = new List<string>();
        var hooks = new EngineStartHooks
        {
            StoreFactory = _ =>
            {
                events.Add("store");
                return HealthyStore();
            },
            TimeProvider = harness.Clock,
            LogDirectory = _logs,
            RequestAdditionalTime = slice =>
            {
                events.Add($"request:{slice.TotalSeconds}");
                harness.Additional.Add((harness.Clock.SecondsSince(harness.Start), slice));
                return true;
            },
        };
        var settings = WriteDbSettings(300);

        var runtime = await EngineRuntime.StartAsync(settings, true, CancellationToken.None, hooks);
        await StopAsync(runtime);

        Assert.NotEmpty(events);
        Assert.Equal("request:30", events[0]);
        Assert.True(events.IndexOf("request:30") < events.IndexOf("store"), string.Join(",", events));
        Assert.Single(harness.Additional);
        Assert.Equal(0, harness.Additional[0].ElapsedSeconds);
        Assert.Equal(TimeSpan.FromSeconds(30), harness.Additional[0].Slice);
    }

    [Fact]
    public async Task ServiceMode_FirstAttemptLongerThan30Seconds_RenewsBeforeFirstSliceRunsOut()
    {
        var harness = new Harness();
        var store = HealthyStore();
        store.BeforeCall = name =>
        {
            if (name == nameof(IWorkflowStore.HasExpectedSchemaAsync))
            {
                harness.Clock.Advance(TimeSpan.FromSeconds(45));
            }
        };
        var hooks = harness.Hooks(storeFactory: _ => store);
        var settings = WriteDbSettings(300);

        var runtime = await EngineRuntime.StartAsync(settings, true, CancellationToken.None, hooks);
        await StopAsync(runtime);

        Assert.Equal(new[] { 0, 20, 40 }, harness.Additional.Select(a => (int)a.ElapsedSeconds).ToArray());
        Assert.All(harness.Additional, a => Assert.Equal(TimeSpan.FromSeconds(30), a.Slice));
        for (var i = 1; i < harness.Additional.Count; i++)
        {
            var previous = harness.Additional[i - 1];
            Assert.True(
                harness.Additional[i].ElapsedSeconds < previous.ElapsedSeconds + previous.Slice.TotalSeconds,
                $"Request {i} at {harness.Additional[i].ElapsedSeconds} s, previous covers until {previous.ElapsedSeconds + previous.Slice.TotalSeconds} s.");
        }
    }

    [Fact]
    public async Task ConsoleMode_HealthyStart_ZeroRequestAdditionalTimeCalls()
    {
        var harness = new Harness();
        var hooks = harness.Hooks(storeFactory: _ => HealthyStore());
        var settings = WriteDbSettings(300);

        var runtime = await EngineRuntime.StartAsync(settings, false, CancellationToken.None, hooks);
        await StopAsync(runtime);

        Assert.Empty(harness.Additional);
    }

    [Fact]
    public async Task Transient_ThenSuccess_Attempt3_StartsWithBackoffDelays()
    {
        var harness = new Harness();
        var stores = new Queue<IWorkflowStore>(new IWorkflowStore[]
        {
            FailingStore(53, "Server not found"),
            FailingStore(53, "Server not found"),
            HealthyStore(),
        });
        var attempts = 0;
        var hooks = harness.Hooks(storeFactory: _ =>
        {
            attempts++;
            return stores.Dequeue();
        });
        var settings = WriteDbSettings(300);

        var runtime = await EngineRuntime.StartAsync(settings, true, CancellationToken.None, hooks);
        await StopAsync(runtime);

        Assert.Equal(3, attempts);
        Assert.Equal(new[] { TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4) }, harness.Delays);
        Assert.Single(harness.Warnings);
        Assert.Contains("Waiting for the database", harness.Warnings[0], StringComparison.Ordinal);
        Assert.Contains("SQL error 53", harness.Warnings[0], StringComparison.Ordinal);
        Assert.Single(harness.Infos);
        Assert.Contains("Database reachable after 6 s", harness.Infos[0], StringComparison.Ordinal);
        Assert.Empty(harness.Errors);
        Assert.Contains(harness.LogLines, l => l.Contains("(attempt 1, elapsed 0 s of 300 s)", StringComparison.Ordinal));
        Assert.Contains(harness.LogLines, l => l.Contains("(attempt 2, elapsed 2 s of 300 s)", StringComparison.Ordinal));
        Assert.Contains(harness.LogLines, l => l.Contains("Database reachable after 6 s", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("GetPublishedByNameAsync", 40501)]
    [InlineData("ListEntryPointsAsync", 53)]
    public async Task LaterStartupDatabaseCall_TransientFailure_IsRetriedThenSucceeds(string method, int sqlNumber)
    {
        var harness = new Harness();
        var first = HealthyStore();
        first.OnCall = name => name == method ? Sql(sqlNumber, "Temporary failure") : null;
        var stores = new Queue<IWorkflowStore>(new IWorkflowStore[] { first, HealthyStore() });
        var attempts = 0;
        var hooks = harness.Hooks(storeFactory: _ =>
        {
            attempts++;
            return stores.Dequeue();
        });
        var settings = WriteDbSettings(300);

        var runtime = await EngineRuntime.StartAsync(settings, true, CancellationToken.None, hooks);
        await StopAsync(runtime);

        Assert.Equal(2, attempts);
        Assert.Equal(new[] { TimeSpan.FromSeconds(2) }, harness.Delays);
        Assert.Single(harness.Warnings);
        Assert.Contains($"SQL error {sqlNumber}", harness.Warnings[0], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(18456, "Login failed for user 'sa'.", "Login failed for user 'sa'.")]
    [InlineData(0, null, "schema is missing or older")]
    public async Task TransientThenPermanent_StopsAtOnceWithPermanentError(int sqlNumber, string? sqlText, string expected)
    {
        var harness = new Harness();
        ScriptedWorkflowStore permanent = sqlNumber == 18456
            ? FailingStore(18456, sqlText!)
            : new ScriptedWorkflowStore { SchemaOk = false };
        var stores = new Queue<IWorkflowStore>(new IWorkflowStore[] { FailingStore(53, "Server not found"), permanent });
        var attempts = 0;
        var hooks = harness.Hooks(storeFactory: _ =>
        {
            attempts++;
            return stores.Dequeue();
        });
        var settings = WriteDbSettings(300);

        var error = await FailAsync(settings, true, CancellationToken.None, hooks);

        Assert.Equal(2, attempts);
        Assert.Equal(new[] { TimeSpan.FromSeconds(2) }, harness.Delays);
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Waited", error.Message, StringComparison.Ordinal);
        Assert.Empty(harness.Infos);
        Assert.Single(harness.Errors);
        Assert.Contains(expected, harness.Errors[0], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(18456, "Login failed for user 'sa'.")]
    [InlineData(4060, "Cannot open database \"NovaIvrFake\" requested by the login.")]
    public async Task PermanentLoginFailure_FailsAtOnce_ZeroRetries(int sqlNumber, string sqlText)
    {
        var harness = new Harness();
        var attempts = 0;
        var hooks = harness.Hooks(storeFactory: _ =>
        {
            attempts++;
            return FailingStore(sqlNumber, sqlText);
        });
        var settings = WriteDbSettings(300);

        var error = await FailAsync(settings, true, CancellationToken.None, hooks);

        Assert.Equal(1, attempts);
        Assert.Empty(harness.Delays);
        Assert.Empty(harness.Warnings);
        Assert.Empty(harness.Errors);
        Assert.Contains($"SQL error {sqlNumber}", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Waited", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, true, "schema is missing or older")]
    [InlineData(true, false, "was not found in the database")]
    public async Task PermanentDatabaseErrors_FailAtOnce_ZeroRetries(bool schemaOk, bool exists, string expected)
    {
        var harness = new Harness();
        var attempts = 0;
        var hooks = harness.Hooks(storeFactory: _ =>
        {
            attempts++;
            return new ScriptedWorkflowStore { SchemaOk = schemaOk, Exists = exists, Published = MakePublished() };
        });
        var settings = WriteDbSettings(300);

        var error = await FailAsync(settings, true, CancellationToken.None, hooks);

        Assert.Equal(1, attempts);
        Assert.Empty(harness.Delays);
        Assert.Empty(harness.Warnings);
        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task InvalidConnectionString_FailsAtOnce_ZeroRetries()
    {
        var harness = new Harness();
        var attempts = 0;
        var hooks = harness.Hooks(storeFactory: _ =>
        {
            attempts++;
            return HealthyStore();
        });
        var settings = WriteDbSettings(300, "Password=Secret123;;Server");

        var error = await FailAsync(settings, true, CancellationToken.None, hooks);

        Assert.Equal(0, attempts);
        Assert.Empty(harness.Delays);
        Assert.Empty(harness.Warnings);
        Assert.Contains("connection string is not valid", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MissingConnectionString_FailsAtOnce_ZeroRetries()
    {
        var harness = new Harness();
        var attempts = 0;
        var hooks = harness.Hooks(storeFactory: _ =>
        {
            attempts++;
            return HealthyStore();
        });
        var settings = WriteDbSettings(300, connectionString: null);

        var error = await FailAsync(settings, true, CancellationToken.None, hooks);

        Assert.Equal(0, attempts);
        Assert.Empty(harness.Delays);
        Assert.Empty(harness.Warnings);
        Assert.Contains("connection string is missing", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WaitEndsWithoutSuccess_FailsWithOldMessagePlusWaitedSecondsFromInjectedClock()
    {
        var harness = new Harness();
        var attempts = 0;
        var hooks = harness.Hooks(storeFactory: _ =>
        {
            attempts++;
            return FailingStore(53, "Server not found");
        });
        var settings = WriteDbSettings(10);
        var started = DateTime.UtcNow;

        var error = await FailAsync(settings, true, CancellationToken.None, hooks);

        var elapsedReal = DateTime.UtcNow - started;
        Assert.True(elapsedReal < TimeSpan.FromSeconds(5), $"The wait must use the injected clock, not wall time; real elapsed {elapsedReal}.");
        Assert.Equal(4, attempts);
        Assert.Equal(new[] { TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(4) }, harness.Delays);
        Assert.Equal(10, harness.Clock.SecondsSince(harness.Start));
        Assert.Equal(
            "The database is not reachable: The IVR database on server 'FakeSqlHost', database 'NovaIvrFake' could not be reached or a command failed. SQL error 53: Server not found Waited 10 s for the database before giving up.",
            error.Message);
        Assert.Single(harness.Warnings);
        Assert.Empty(harness.Infos);
        Assert.Single(harness.Errors);
        Assert.Contains("Waited 10 s for the database before giving up.", harness.Errors[0], StringComparison.Ordinal);
        Assert.Contains(harness.LogLines, l => l.Contains("(attempt 4, elapsed 10 s of 10 s)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WaitNeverExceedsBudget_LastDelayIsCutToRemainingBudget()
    {
        var harness = new Harness();
        var hooks = harness.Hooks(storeFactory: _ => FailingStore(53, "Server not found"));
        var settings = WriteDbSettings(12);

        await FailAsync(settings, true, CancellationToken.None, hooks);

        // 2, 4, then 8 would pass 12, so the last delay is cut to 6.
        Assert.Equal(new[] { TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(6) }, harness.Delays);
        Assert.Equal(12, harness.Clock.SecondsSince(harness.Start));
    }

    [Fact]
    public async Task DatabaseStartWaitSecondsZero_FailsAtOnceLikeToday()
    {
        var harness = new Harness();
        var attempts = 0;
        var hooks = harness.Hooks(storeFactory: _ =>
        {
            attempts++;
            return FailingStore(53, "Server not found");
        });
        var settings = WriteDbSettings(0);

        var error = await FailAsync(settings, true, CancellationToken.None, hooks);

        Assert.Equal(1, attempts);
        Assert.Empty(harness.Delays);
        Assert.Empty(harness.Warnings);
        Assert.Empty(harness.Errors);
        Assert.Equal(
            "The database is not reachable: The IVR database on server 'FakeSqlHost', database 'NovaIvrFake' could not be reached or a command failed. SQL error 53: Server not found",
            error.Message);
    }

    [Fact]
    public async Task ConsoleMode_TransientError_NoWaiting()
    {
        var harness = new Harness();
        var attempts = 0;
        var hooks = harness.Hooks(storeFactory: _ =>
        {
            attempts++;
            return FailingStore(53, "Server not found");
        });
        var settings = WriteDbSettings(300);

        var error = await FailAsync(settings, false, CancellationToken.None, hooks);

        Assert.Equal(1, attempts);
        Assert.Empty(harness.Delays);
        Assert.Empty(harness.Warnings);
        Assert.Empty(harness.Errors);
        Assert.Equal(
            "The database is not reachable: The IVR database on server 'FakeSqlHost', database 'NovaIvrFake' could not be reached or a command failed. SQL error 53: Server not found",
            error.Message);
    }

    [Fact]
    public async Task Cancellation_DuringWait_EndsQuicklyAndCleanly_NoFailureLogged()
    {
        var harness = new Harness();
        using var cts = new CancellationTokenSource();
        var hooks = new EngineStartHooks
        {
            StoreFactory = _ => FailingStore(53, "Server not found"),
            TimeProvider = harness.Clock,
            LogDirectory = _logs,
            LogLine = harness.LogLines.Add,
            EventWarning = harness.Warnings.Add,
            EventInformation = harness.Infos.Add,
            EventError = harness.Errors.Add,
            Delay = (_, token) =>
            {
                cts.Cancel();
                throw new OperationCanceledException(token);
            },
        };
        var settings = WriteDbSettings(300);
        var started = DateTime.UtcNow;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => EngineRuntime.StartAsync(settings, true, cts.Token, hooks));

        var elapsed = DateTime.UtcNow - started;
        Assert.True(elapsed < TimeSpan.FromSeconds(5), $"Cancellation took {elapsed}.");
        Assert.Single(harness.Warnings);
        Assert.Empty(harness.Infos);
        Assert.Empty(harness.Errors);
        Assert.DoesNotContain(harness.LogLines, l => l.Contains("Waited", StringComparison.Ordinal));
        Assert.DoesNotContain(harness.LogLines, l => l.Contains("failed", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task RequestAdditionalTime_SlicesSentBeforePreviousSliceRunsOut()
    {
        var harness = new Harness();
        var hooks = harness.Hooks(storeFactory: _ => FailingStore(53, "Server not found"));
        var settings = WriteDbSettings(300);

        await FailAsync(settings, true, CancellationToken.None, hooks);

        Assert.NotEmpty(harness.Additional);
        Assert.All(harness.Additional, a => Assert.Equal(TimeSpan.FromSeconds(30), a.Slice));
        Assert.Equal(0, harness.Additional[0].ElapsedSeconds);
        for (var i = 1; i < harness.Additional.Count; i++)
        {
            var previous = harness.Additional[i - 1];
            Assert.True(
                harness.Additional[i].ElapsedSeconds < previous.ElapsedSeconds + previous.Slice.TotalSeconds,
                $"Slice {i} requested at {harness.Additional[i].ElapsedSeconds} s, previous slice covers until {previous.ElapsedSeconds + previous.Slice.TotalSeconds} s.");
        }

        Assert.True(harness.Additional[^1].ElapsedSeconds <= 300);
    }

    [Fact]
    public async Task LogLinesAndEventMessages_NeverContainConnectionStringOrPassword()
    {
        var harness = new Harness();
        var hooks = harness.Hooks(storeFactory: _ => FailingStore(53, "Server not found"));
        var settings = WriteDbSettings(6);

        var error = await FailAsync(settings, true, CancellationToken.None, hooks);

        var all = harness.LogLines.Concat(harness.Warnings).Concat(harness.Infos).Concat(harness.Errors).Append(error.Message).ToList();
        foreach (var line in all)
        {
            Assert.DoesNotContain(FakePassword, line, StringComparison.Ordinal);
            Assert.DoesNotContain(FakeConnectionString, line, StringComparison.Ordinal);
            Assert.DoesNotContain("Password=", line, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains(harness.Warnings, w => w.Contains("FakeSqlHost", StringComparison.Ordinal)
                                               && w.Contains("NovaIvrFake", StringComparison.Ordinal)
                                               && w.Contains("SQL error 53", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WaitLines_GoToEngineLogFile_NovaIvrEngineDateLog()
    {
        var harness = new Harness();
        var stores = new Queue<IWorkflowStore>(new IWorkflowStore[] { FailingStore(53, "Server not found"), HealthyStore() });
        var hooks = harness.Hooks(logDirectory: _logs, storeFactory: _ => stores.Dequeue());
        var settings = WriteDbSettings(300);

        var runtime = await EngineRuntime.StartAsync(settings, true, CancellationToken.None, hooks);
        await StopAsync(runtime);

        var expectedName = $"nova-ivr-engine-{DateTime.Today:yyyyMMdd}.log";
        var file = Path.Combine(_logs, expectedName);
        Assert.True(File.Exists(file), $"Expected engine log file {file}");
        var text = File.ReadAllText(file);
        Assert.Contains("Waiting for the database (attempt 1, elapsed 0 s of 300 s): server 'FakeSqlHost', database 'NovaIvrFake', SQL error 53: Server not found", text, StringComparison.Ordinal);
        Assert.Contains("Database reachable after 2 s", text, StringComparison.Ordinal);
    }
}
