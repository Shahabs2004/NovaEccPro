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

    public Task WaitAsync(TimeSpan timeout, CancellationToken cancellationToken) =>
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

    public CucmBackgroundService(IServiceProvider services, ILogger<CucmBackgroundService> logger)
    {
        _services = services;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Start the called-name resolution queue processor.
        _ = Task.Run(() => ProcessResolutionQueueAsync(stoppingToken), stoppingToken);

        // Periodic AXL refresh.
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RefreshAxlAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "AXL background refresh failed");
            }

            // Wait for the refresh interval, or wake up early when settings are saved or the
            // snapshot was refreshed manually.
            try
            {
                var settings = GetCucmSettings();
                var delay = TimeSpan.FromSeconds(Math.Max(10, settings.AxlRefreshSeconds));
                await GetRequiredService<CucmRefreshSignal>().WaitAsync(delay, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task RefreshAxlAsync(CancellationToken cancellationToken)
    {
        var settings = GetCucmSettings();
        if (!settings.AxlEnabled || string.IsNullOrWhiteSpace(settings.AxlHost))
            return;

        var resolver = GetRequiredService<CucmCalledNameResolver>();
        var result = await resolver.RefreshDirectoryAsync(settings, cancellationToken);

        if (result.Ok)
            _logger.LogInformation("AXL refresh loaded {RowCount} rows into the directory snapshot", result.Rows);
        else
            _logger.LogDebug("AXL refresh skipped or failed: {Message}", result.Message);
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
                requestLog.SetCalledName(item.RecordId, result.DisplayName, result.source);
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


