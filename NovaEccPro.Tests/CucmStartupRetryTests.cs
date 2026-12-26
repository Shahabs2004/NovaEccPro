using Xunit;
using NovaEccPro;
using NovaEccPro.Data;
using NovaEccPro.Web;
using Moq;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace NovaEccPro.Tests;

/// <summary>Collects log entries so tests can assert on levels and text without a log sink.</summary>
internal sealed class RecordingLogger<T> : ILogger<T>
{
    public List<(LogLevel Level, string Message)> Entries { get; } = new();

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        lock (Entries) Entries.Add((logLevel, formatter(state, exception)));
    }

    public List<string> Messages(LogLevel level)
    {
        lock (Entries) return Entries.Where(e => e.Level == level).Select(e => e.Message).ToList();
    }

    public List<string> AllMessages()
    {
        lock (Entries) return Entries.Select(e => e.Message).ToList();
    }
}

/// <summary>Moves the clock by hand so backoff and warning limits can be tested without waiting.</summary>
internal sealed class RetryFakeClock
{
    public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    public DateTimeOffset Read() => Now;
}

/// <summary>
/// Verifies the startup retry around a failed or empty AXL directory refresh: fast backoff until the
/// first snapshot, normal interval afterwards, no fast retry for authentication failures, a cap on
/// fast retries per streak, a warning rate limit, one information line on the first success,
/// and redaction of secrets in every log line.
/// </summary>
public class CucmStartupRetryTests
{
    private sealed class LoopHarness
    {
        public readonly RetryFakeClock Clock = new();
        public readonly RecordingLogger<CucmBackgroundService> Logs = new();
        public readonly List<TimeSpan> Waits = new();
        public readonly Queue<bool> Signals = new();
        public readonly Mock<CucmAxlClient> Axl;
        public readonly CucmDirectoryCache Cache;
        public readonly SettingsStore Store;
        public readonly CucmRefreshSignal Signal = new();
        public readonly CucmRefreshStatus RefreshStatus = new();
        public readonly ServiceProvider Services;
        public bool AdvanceClockOnWait;

        public LoopHarness(Action<CucmSettings>? configure = null)
        {
            var settings = new AppSettings();
            settings.Cucm.AxlEnabled = true;
            settings.Cucm.AxlHost = "cucm.example";
            settings.Cucm.AxlRefreshSeconds = 300;
            settings.Cucm.NameFieldPriority = "FirstLast,AlertingName,Display,Description";
            settings.Cucm.NameFormat = "{FirstName} {LastName}";
            configure?.Invoke(settings.Cucm);
            Store = new SettingsStore(settings);

            Axl = new Mock<CucmAxlClient>(Mock.Of<ILogger<CucmAxlClient>>());
            Axl.Setup(a => a.QueryDetailedAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new AxlQueryResult(null, null, null, "0 rows"));

            Cache = new CucmDirectoryCache(Mock.Of<ILogger<CucmDirectoryCache>>());
            var database = new Mock<Database>(TestSettingsStoreFactory.Create(), Mock.Of<ILogger<Database>>());
            var uds = new Mock<CucmUdsClient>(Mock.Of<ILogger<CucmUdsClient>>());
            var resolver = new CucmCalledNameResolver(
                database.Object, Axl.Object, uds.Object, Cache, Mock.Of<ILogger<CucmCalledNameResolver>>());

            var services = new ServiceCollection();
            services.AddSingleton(Store);
            services.AddSingleton(Cache);
            services.AddSingleton(Signal);
            services.AddSingleton(RefreshStatus);
            services.AddSingleton(resolver);
            Services = services.BuildServiceProvider();
        }

        public async Task Run(int iterations)
        {
            using var cts = new CancellationTokenSource();
            var wait = new Func<TimeSpan, CancellationToken, Task<bool>>((delay, _) =>
            {
                Waits.Add(delay);
                if (AdvanceClockOnWait) Clock.Now = Clock.Now.Add(delay);
                var signalled = Signals.Count > 0 && Signals.Dequeue();
                if (Waits.Count >= iterations) cts.Cancel();
                return Task.FromResult(signalled);
            });

            var service = new CucmBackgroundService(Services, Logs, wait, () => Clock.Now);
            await service.RunAxlLoopAsync(cts.Token);
        }

        public List<string> Warnings() => Logs.Messages(LogLevel.Warning);
    }

    private static CucmAxlClient.AxlRow Row(string dn, string first, string last) =>
        new(new List<string> { dn, "", "", "", "", "", "", first, last });

    private static AxlQueryResult Rows(params CucmAxlClient.AxlRow[] rows) =>
        new(rows, 200, null, null);

    private static AxlQueryResult HttpFailure(int status, string reasonText) =>
        new(null, status, null, reasonText);

    private static TimeSpan Seconds(int value) => TimeSpan.FromSeconds(value);

    [Fact]
    public async Task FailedRefreshBeforeFirstSnapshot_UsesFastBackoff_10_30_60_60()
    {
        var h = new LoopHarness();
        h.Axl.Setup(a => a.QueryDetailedAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(HttpFailure(500, "Internal Server Error"));

        await h.Run(4);

        Assert.Equal(new[] { Seconds(10), Seconds(30), Seconds(60), Seconds(60) }, h.Waits);
    }

    [Fact]
    public async Task AfterFirstSuccess_DelayReturnsToNormalInterval()
    {
        var h = new LoopHarness();
        h.Axl.SetupSequence(a => a.QueryDetailedAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(HttpFailure(500, "Internal Server Error"))
            .ReturnsAsync(Rows(Row("400", "Sara", "Ahmadi")))
            .ReturnsAsync(Rows(Row("400", "Sara", "Ahmadi")));

        await h.Run(3);

        Assert.Equal(new[] { Seconds(10), Seconds(300), Seconds(300) }, h.Waits);
    }

    [Fact]
    public async Task FastBackoff_IsCappedByNormalInterval()
    {
        var h = new LoopHarness(c => c.AxlRefreshSeconds = 15);
        h.Axl.Setup(a => a.QueryDetailedAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(HttpFailure(500, "Internal Server Error"));

        await h.Run(3);

        Assert.Equal(new[] { Seconds(10), Seconds(15), Seconds(15) }, h.Waits);
    }

    [Fact]
    public async Task EmptyRowsBeforeFirstSnapshot_IsRetriedWithFastBackoff()
    {
        var h = new LoopHarness();
        h.Axl.Setup(a => a.QueryDetailedAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Rows());

        await h.Run(2);

        Assert.Equal(new[] { Seconds(10), Seconds(30) }, h.Waits);
        Assert.Contains(h.Warnings(), w => w.Contains("0 rows", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EmptyRowsWithExistingSnapshot_UsesNormalInterval()
    {
        var h = new LoopHarness();
        h.Cache.LoadFromAxl(new[] { Row("400", "Sara", "Ahmadi") }, h.Store.Current.Cucm);
        h.Axl.Setup(a => a.QueryDetailedAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Rows());

        await h.Run(2);

        Assert.Equal(new[] { Seconds(300), Seconds(300) }, h.Waits);
        Assert.Contains(h.Warnings(), w => w.Contains("The previous snapshot is kept.", StringComparison.Ordinal));
        Assert.Contains(h.Warnings(), w => w.Contains("0 rows", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FailedRefreshWithExistingSnapshot_UsesNormalInterval()
    {
        var h = new LoopHarness();
        h.Cache.LoadFromAxl(new[] { Row("400", "Sara", "Ahmadi") }, h.Store.Current.Cucm);
        h.Axl.Setup(a => a.QueryDetailedAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(HttpFailure(500, "Internal Server Error"));

        await h.Run(2);

        Assert.Equal(new[] { Seconds(300), Seconds(300) }, h.Waits);
        Assert.Contains(h.Warnings(), w => w.Contains("The previous snapshot is kept.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ManualSignal_WakesTheLoopAndResetsFastStreak()
    {
        var h = new LoopHarness();
        h.Axl.Setup(a => a.QueryDetailedAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(HttpFailure(500, "Internal Server Error"));
        // The first wait is woken by a settings save or manual Refresh signal.
        h.Signals.Enqueue(true);

        await h.Run(2);

        // Without the reset the second wait would be 30 s.
        Assert.Equal(new[] { Seconds(10), Seconds(10) }, h.Waits);
    }

    [Fact]
    public async Task RepeatedFailures_LogWarningAtMostOncePerMinute()
    {
        var h = new LoopHarness { AdvanceClockOnWait = true };
        h.Axl.Setup(a => a.QueryDetailedAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(HttpFailure(500, "Internal Server Error"));

        await h.Run(5);

        var warnings = h.Warnings();
        Assert.Equal(3, warnings.Count);
        Assert.Contains("(attempt 1)", warnings[0]);
        Assert.Contains("(attempt 4)", warnings[1]);
        Assert.Contains("(attempt 5)", warnings[2]);
    }

    [Fact]
    public async Task FirstSuccess_LogsInformationOnce()
    {
        var h = new LoopHarness();
        h.Axl.SetupSequence(a => a.QueryDetailedAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(HttpFailure(500, "Internal Server Error"))
            .ReturnsAsync(Rows(Row("400", "Sara", "Ahmadi")))
            .ReturnsAsync(Rows(Row("400", "Sara", "Ahmadi")))
            .ReturnsAsync(Rows(Row("400", "Sara", "Ahmadi")));

        await h.Run(4);

        var infos = h.Logs.Messages(LogLevel.Information);
        Assert.Single(infos, i => i.Contains("after", StringComparison.Ordinal));
        Assert.Single(infos, i => i.Contains("after", StringComparison.Ordinal)
            && i.Contains("2 attempt(s)", StringComparison.Ordinal));
        // Later successes keep the existing information line.
        Assert.Equal(2, infos.Count(i => i.Contains("into the directory snapshot", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task HttpFailure_ReasonShowsStatusAndFault()
    {
        var h = new LoopHarness();
        h.Axl.Setup(a => a.QueryDetailedAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(HttpFailure(503, "Service Unavailable: AXL Error: SQL error while running the query"));

        await h.Run(1);

        Assert.Contains(h.Warnings(),
            w => w.Contains("HTTP 503 Service Unavailable: AXL Error: SQL error while running the query", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExceptionFailure_ReasonShowsExceptionTypeAndMessage()
    {
        var h = new LoopHarness();
        h.Axl.Setup(a => a.QueryDetailedAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("socket closed"));

        await h.Run(1);

        Assert.Contains(h.Warnings(),
            w => w.Contains("InvalidOperationException: socket closed", StringComparison.Ordinal));
        Assert.Equal(new[] { Seconds(10) }, h.Waits);
    }

    [Fact]
    public async Task SecretsInReason_AreRedactedFromLogLines()
    {
        var h = new LoopHarness(c =>
        {
            c.AxlPassword = "S3cretPass!";
            c.UdsPassword = "UdsSecret9";
        });
        h.Axl.Setup(a => a.QueryDetailedAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(HttpFailure(401,
                "Unauthorized from https://bob:S3cretPass!@cucm.example:8443/axl/ " +
                "password S3cretPass! uds UdsSecret9 Authorization: Basic dXNlcjpwYXNz Basic dXNlcjpwYXNz"));

        await h.Run(1);

        var warning = Assert.Single(h.Warnings());
        Assert.DoesNotContain("S3cretPass!", warning);
        Assert.DoesNotContain("UdsSecret9", warning);
        Assert.DoesNotContain("dXNlcjpwYXNz", warning);
        Assert.DoesNotContain("bob:", warning);
        Assert.Contains("://***@", warning);
        Assert.Contains("***", warning);
        Assert.All(h.Logs.AllMessages(), m =>
        {
            Assert.DoesNotContain("S3cretPass!", m);
            Assert.DoesNotContain("UdsSecret9", m);
            Assert.DoesNotContain("dXNlcjpwYXNz", m);
        });
    }

    [Fact]
    public async Task AuthenticationFailure401_IsNotFastRetried_AndWarns()
    {
        var h = new LoopHarness { AdvanceClockOnWait = true };
        h.Axl.Setup(a => a.QueryDetailedAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(HttpFailure(401, "Unauthorized"));

        await h.Run(2);

        Assert.Equal(new[] { Seconds(300), Seconds(300) }, h.Waits);
        var warnings = h.Warnings();
        Assert.Equal(2, warnings.Count);
        Assert.All(warnings, w => Assert.Contains("HTTP 401 Unauthorized", w, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AuthenticationFailure403_IsNotFastRetried_AndWarns()
    {
        var h = new LoopHarness { AdvanceClockOnWait = true };
        h.Axl.Setup(a => a.QueryDetailedAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(HttpFailure(403, "Forbidden"));

        await h.Run(2);

        Assert.Equal(new[] { Seconds(300), Seconds(300) }, h.Waits);
        var warnings = h.Warnings();
        Assert.Equal(2, warnings.Count);
        Assert.All(warnings, w => Assert.Contains("HTTP 403 Forbidden", w, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AuthenticationFailedFault_IsNotFastRetried()
    {
        var h = new LoopHarness();
        h.Axl.Setup(a => a.QueryDetailedAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(HttpFailure(500, "Internal Server Error: AXL Error: Authentication failed"));

        await h.Run(2);

        Assert.Equal(new[] { Seconds(300), Seconds(300) }, h.Waits);
        Assert.Contains(h.Warnings(), w => w.Contains("Authentication failed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FastRetries_StopAfterTenFastAttempts()
    {
        var h = new LoopHarness();
        h.Axl.Setup(a => a.QueryDetailedAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(HttpFailure(500, "Internal Server Error"));

        await h.Run(12);

        var expected = new List<TimeSpan> { Seconds(10), Seconds(30) };
        for (var i = 0; i < 8; i++) expected.Add(Seconds(60));
        expected.Add(Seconds(300));
        expected.Add(Seconds(300));

        Assert.Equal(expected, h.Waits);
        Assert.Equal(10, h.Waits.Count(w => w < Seconds(300)));
    }

    [Fact]
    public async Task Loop_RecordsFailedRefreshStatus()
    {
        var h = new LoopHarness();
        h.Axl.Setup(a => a.QueryDetailedAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(HttpFailure(500, "Internal Server Error"));

        await h.Run(1);

        var snapshot = h.RefreshStatus.Snapshot();
        Assert.Equal("failed", snapshot.Result);
        Assert.Equal(0, snapshot.Rows);
        Assert.Equal(h.Clock.Now, snapshot.LastRefreshUtc);
        Assert.Contains("Internal Server Error", snapshot.Reason);
    }

    [Fact]
    public async Task Loop_RecordsSuccessfulRefreshStatus()
    {
        var h = new LoopHarness();
        h.Axl.Setup(a => a.QueryDetailedAsync(It.IsAny<CucmSettings>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Rows(Row("400", "Sara", "Ahmadi")));

        await h.Run(1);

        var snapshot = h.RefreshStatus.Snapshot();
        Assert.Equal("ok", snapshot.Result);
        Assert.Equal(1, snapshot.Rows);
        Assert.Equal(h.Clock.Now, snapshot.LastRefreshUtc);
        Assert.Equal(string.Empty, snapshot.Reason);
    }

    [Fact]
    public async Task SignalWait_ReturnsTrueWhenRequestedImmediately()
    {
        var signal = new CucmRefreshSignal();
        signal.Request();

        var woken = await signal.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
        var timedOut = await signal.WaitAsync(TimeSpan.FromMilliseconds(10), CancellationToken.None);

        Assert.True(woken);
        Assert.False(timedOut);
    }
}
