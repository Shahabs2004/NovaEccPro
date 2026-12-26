using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace NovaEccPro.Web;

/// <summary>
/// Asks the background directory refresh to run now instead of waiting for the next interval.
/// Signalled when settings are saved and by the Refresh button.
/// </summary>
public sealed class CucmRefreshSignal
{
    private readonly SemaphoreSlim _signal = new(0, 1);

    /// <summary>Requests one refresh; repeated requests collapse into one.</summary>
    public void Request()
    {
        try
        {
            _signal.Release();
        }
        catch (SemaphoreFullException)
        {
            // A refresh is already pending.
        }
    }

    /// <summary>Waits for a request or for the timeout; returns true when a request woke the wait.</summary>
    public Task<bool> WaitAsync(TimeSpan timeout, CancellationToken cancellationToken) =>
        _signal.WaitAsync(timeout, cancellationToken);
}

/// <summary>
/// Hosted service that performs background AXL directory refreshes and processes the
/// queued name resolution work after the CUCM response is sent.
/// </summary>
public sealed class CucmBackgroundService : BackgroundService
{
    private readonly IServiceProvider _services;
    private readonly ILogger<CucmBackgroundService> _logger;
    private readonly Func<TimeSpan, CancellationToken, Task<bool>> _wait;
    private readonly Func<DateTimeOffset> _clock;

    public CucmBackgroundService(IServiceProvider services, ILogger<CucmBackgroundService> logger)
        : this(services, logger, null, null)
    {
    }

    /// <summary>Test seam: replaces the wait and the clock so backoff can be checked without waiting.</summary>
    internal CucmBackgroundService(
        IServiceProvider services,
        ILogger<CucmBackgroundService> logger,
        Func<TimeSpan, CancellationToken, Task<bool>>? wait,
        Func<DateTimeOffset>? clock)
    {
        _services = services;
        _logger = logger;
        _wait = wait ?? ((delay, token) => GetRequiredService<CucmRefreshSignal>().WaitAsync(delay, token));
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Start the called-name resolution queue processor.
        _ = Task.Run(() => ProcessResolutionQueueAsync(stoppingToken), stoppingToken);

        // Periodic AXL refresh with startup retry.
        await RunAxlLoopAsync(stoppingToken);
    }

    /// <summary>
    /// Refreshes the AXL directory snapshot on a loop. Until the first snapshot loads, a failed or
    /// empty refresh retries after 10 s, 30 s, then 60 s, capped at 10 fast attempts per failure streak
    /// and at the normal interval. Authentication failures are never fast-retried. A settings save or
    /// a manual Refresh signals the loop, which starts a new streak and refreshes right away.
    /// </summary>
    internal async Task RunAxlLoopAsync(CancellationToken stoppingToken)
    {
        var limiter = new WarningLimiter(_clock);
        var attempts = 0;
        var fastAttempts = 0;
        var firstSuccessLogged = false;

        while (!stoppingToken.IsCancellationRequested)
        {
            var settings = GetCucmSettings();
            var delay = AxlRetryPolicy.NormalDelay(settings);
            var enabled = settings.AxlEnabled && !string.IsNullOrWhiteSpace(settings.AxlHost);

            if (enabled)
            {
                var cache = GetRequiredService<CucmDirectoryCache>();
                var result = await TryRefreshAsync(settings, stoppingToken);
                if (result is null) break;

                GetRequiredService<CucmRefreshStatus>().Record(result, settings, _clock());

                var success = result.Ok && cache.HasSnapshot;
                if (success)
                {
                    attempts++;
                    if (!firstSuccessLogged)
                    {
                        firstSuccessLogged = true;
                        _logger.LogInformation(
                            "AXL refresh loaded {Rows} rows after {Attempts} attempt(s).",
                            result.Rows, attempts);
                    }
                    else
                    {
                        _logger.LogInformation(
                            "AXL refresh loaded {RowCount} rows into the directory snapshot",
                            result.Rows);
                    }

                    attempts = 0;
                    fastAttempts = 0;
                    limiter.Reset();
                }
                else
                {
                    attempts++;
                    var reason = LogRedaction.Redact(
                        AxlRetryPolicy.BuildReason(result.HttpStatus, result.ErrorType, result.ErrorText),
                        settings);
                    var retryDelay = AxlRetryPolicy.NormalDelay(settings);

                    if (!result.IsAuthFailure && !cache.HasSnapshot && fastAttempts < AxlRetryPolicy.MaxFastAttempts)
                    {
                        var step = AxlRetryPolicy.FastDelay(fastAttempts);
                        retryDelay = step < retryDelay ? step : retryDelay;
                        fastAttempts++;
                    }

                    if (limiter.ShouldLog())
                    {
                        if (!cache.HasSnapshot)
                        {
                            _logger.LogWarning(
                                "AXL directory refresh failed before the first snapshot (attempt {Attempt}): {Reason}. Next retry in {DelaySeconds} s.",
                                attempts, reason, (int)retryDelay.TotalSeconds);
                        }
                        else
                        {
                            _logger.LogWarning(
                                "AXL directory refresh failed: {Reason}. The previous snapshot is kept.",
                                reason);
                        }
                    }

                    delay = retryDelay;
                }
            }

            // Wait for the next refresh, or wake up early when settings are saved or the
            // snapshot was refreshed manually.
            bool signalled;
            try
            {
                signalled = await _wait(delay, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (signalled)
            {
                // Settings save or manual Refresh: start a new failure streak.
                attempts = 0;
                fastAttempts = 0;
                limiter.Reset();
            }
        }
    }

    /// <summary>Runs one refresh; returns null when the service is stopping.</summary>
    private async Task<CucmRefreshResult?> TryRefreshAsync(CucmSettings settings, CancellationToken cancellationToken)
    {
        try
        {
            var resolver = GetRequiredService<CucmCalledNameResolver>();
            return await resolver.RefreshDirectoryAsync(settings, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            return new CucmRefreshResult(
                false, 0, $"AXL refresh failed: {ex.GetType().Name}: {ex.Message}",
                HttpStatus: null, ErrorType: ex.GetType().Name, ErrorText: ex.Message);
        }
    }

    private async Task ProcessResolutionQueueAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                var queue = GetRequiredService<CalledNameResolutionQueue>();
                await queue.ProcessNextAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Called-name resolution queue processing failed");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
        }
    }

    private CucmSettings GetCucmSettings()
    {
        var settingsStore = GetRequiredService<SettingsStore>();
        return settingsStore.Current.Cucm;
    }

    private T GetRequiredService<T>() where T : notnull
    {
        return _services.GetRequiredService<T>();
    }
}

/// <summary>Which name on the request record a background resolution updates.</summary>
public enum RequestNameTarget
{
    Caller,
    Called
}

/// <summary>
/// Bounded queue for name resolution work. After the CUCM response is sent, the caller enqueues
/// (recordId, number, settingsSnapshot) and this service resolves the name and updates the
/// record inside RequestLog's lock.
/// </summary>
public sealed class CalledNameResolutionQueue
{
    private readonly ILogger<CalledNameResolutionQueue> _logger;
    private readonly IServiceProvider _services;
    private readonly object _gate = new();
    private readonly Queue<ResolutionWorkItem> _queue = new();
    public const int MaxQueueSize = 500;

    public CalledNameResolutionQueue(ILogger<CalledNameResolutionQueue> logger, IServiceProvider services)
    {
        _logger = logger;
        _services = services;
    }

    /// <summary>
    /// Enqueues a called-name resolution. Returns false when the queue is full.
    /// </summary>
    public bool Enqueue(long recordId, string? transformedCalledNumber, string? calledNumber, CucmSettings settings)
        => Enqueue(new ResolutionWorkItem(recordId, RequestNameTarget.Called, transformedCalledNumber, calledNumber, settings));

    /// <summary>Enqueues a caller-name resolution; the result updates the record's caller name.</summary>
    public bool EnqueueCaller(long recordId, string? callerNumber, CucmSettings settings)
        => Enqueue(new ResolutionWorkItem(recordId, RequestNameTarget.Caller, null, callerNumber, settings));

    private bool Enqueue(ResolutionWorkItem item)
    {
        lock (_gate)
        {
            if (_queue.Count >= MaxQueueSize) return false;
            _queue.Enqueue(item);
            return true;
        }
    }

    /// <summary>
    /// Processes the next item in the queue. Called by the background service.
    /// </summary>
    public async Task ProcessNextAsync(CancellationToken cancellationToken)
    {
        ResolutionWorkItem? item = null;

        lock (_gate)
        {
            if (_queue.Count > 0)
                item = _queue.Dequeue();
        }

        if (item is null) return;

        try
        {
            var resolver = _services.GetRequiredService<CucmCalledNameResolver>();
            var result = await resolver.ResolveAsync(item.Settings, item.TransformedCalledNumber, item.CalledNumber, cancellationToken);

            // Update the record inside RequestLog's lock.
            var requestLog = _services.GetRequiredService<RequestLog>();
            if (item.Target == RequestNameTarget.Caller)
                requestLog.SetCallerName(item.RecordId, result.name);
            else
                requestLog.SetCalledName(item.RecordId, result.name, result.source);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Called-name resolution failed for record {RecordId}", item.RecordId);
        }
    }

    private sealed record ResolutionWorkItem(
        long RecordId,
        RequestNameTarget Target,
        string? TransformedCalledNumber,
        string? CalledNumber,
        CucmSettings Settings);
}


