using Microsoft.Extensions.Hosting;
using NovaIvr.Telephony;

namespace NovaIvr.Engine;

public sealed class RecordingRetentionBackgroundService : BackgroundService
{
    private readonly EngineConfiguration _configuration;
    private readonly IRecordingActivityTracker _tracker;
    private readonly SipLog? _log;
    private string? _lastError;

    public RecordingRetentionBackgroundService(
        EngineConfiguration configuration,
        IRecordingActivityTracker tracker,
        SipLog? log = null)
    {
        _configuration = configuration;
        _tracker = tracker;
        _log = log;
    }

    public Task RunAsync(CancellationToken stoppingToken) => ExecuteAsync(stoppingToken);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_configuration.RecordingRetentionDays <= 0)
        {
            return;
        }

        var root = RecordingCleanup.ResolveRecordingsRoot(_configuration.Sip.RecordingsFolder);
        var interval = TimeSpan.FromMinutes(_configuration.RecordingCleanupIntervalMinutes);

        // One pass at startup.
        await RunOnePassAsync(root, stoppingToken).ConfigureAwait(false);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(interval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (stoppingToken.IsCancellationRequested)
            {
                break;
            }

            await RunOnePassAsync(root, stoppingToken).ConfigureAwait(false);
        }
    }

    private async Task RunOnePassAsync(string root, CancellationToken cancellationToken)
    {
        try
        {
            var result = await RecordingCleanup.RunPassAsync(
                root,
                _tracker,
                _configuration.RecordingRetentionDays,
                DateTimeOffset.UtcNow,
                dryRun: false,
                cancellationToken).ConfigureAwait(false);

            if (result.FilesDeleted > 0 || result.FoldersRemoved > 0 || result.Errors > 0)
            {
                var message =
                    $"Recordings cleanup: files deleted {result.FilesDeleted}, folders removed {result.FoldersRemoved}, " +
                    $"bytes freed {result.BytesFreed}, errors {result.Errors}, skipped active {result.SkippedActive}.";
                if (_log != null)
                {
                    _log.Info(message);
                }
                else
                {
                    EngineEventLog.WriteInformation(message);
                }
            }

            if (result.Errors == 0)
            {
                if (_lastError != null)
                {
                    if (_log != null) _log.Info("Recordings cleanup recovered.");
                    else EngineEventLog.WriteInformation("Recordings cleanup recovered.");
                    _lastError = null;
                }
            }
            else
            {
                // Errors counted but pass succeeded; not a fatal loop error.
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The service is stopping; cancellation during a pass is not an error.
        }
        catch (Exception ex)
        {
            if (!string.Equals(_lastError, ex.GetType().Name + ": " + ex.Message, StringComparison.Ordinal))
            {
                if (_log != null) _log.Error($"Recordings cleanup failed: {ex.GetType().Name}: {ex.Message}");
                else EngineEventLog.WriteError($"Recordings cleanup failed: {ex.GetType().Name}: {ex.Message}");
                _lastError = ex.GetType().Name + ": " + ex.Message;
            }
        }
    }
}