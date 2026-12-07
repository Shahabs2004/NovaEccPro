using NovaCdr.Core.Cucm;
using NovaCdr.Core.Data;

namespace NovaCdr;

public sealed record SyncOutcome(bool Ok, string Message, int Rows);

/// <summary>When the directory was last read from CUCM and how it went.</summary>
public sealed record SyncStatus(DateTimeOffset? LastAttemptUtc, DateTimeOffset? LastSuccessUtc, int Rows, string? Error, bool Running);

/// <summary>
/// Reads the directory from CUCM and stores it. One run at a time; a failed run is recorded and
/// never thrown, and stores nothing, so a CUCM outage cannot damage the directory.
/// </summary>
public sealed class DirectorySync
{
    private readonly Func<AxlSettings?> _settings;
    private readonly Func<AxlSettings, CancellationToken, Task<IReadOnlyList<AxlDirectoryRow>>> _query;
    private readonly Func<IReadOnlyList<Extension>, CancellationToken, Task<int>> _save;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _statusGate = new();
    private SyncStatus _status = new(null, null, 0, null, false);

    public DirectorySync(
        Func<AxlSettings?> settings,
        Func<AxlSettings, CancellationToken, Task<IReadOnlyList<AxlDirectoryRow>>> query,
        Func<IReadOnlyList<Extension>, CancellationToken, Task<int>> save,
        TimeProvider clock)
    {
        _settings = settings;
        _query = query;
        _save = save;
        _clock = clock;
    }

    public SyncStatus Status
    {
        get { lock (_statusGate) return _status; }
    }

    public async Task<SyncOutcome> RunAsync(CancellationToken ct)
    {
        var settings = _settings();
        if (settings is null) return new SyncOutcome(false, "CUCM directory sync is not set up: enter the host and user first.", 0);
        if (!await _gate.WaitAsync(0, CancellationToken.None))
            return new SyncOutcome(false, "A sync is already running.", 0);

        try
        {
            var started = _clock.GetUtcNow();
            Update(s => s with { LastAttemptUtc = started, Running = true });
            try
            {
                var rows = DirectoryMapper.ToExtensions(await _query(settings, ct));
                if (rows.Count > 0) await _save(rows, ct);
                Update(s => s with { LastSuccessUtc = _clock.GetUtcNow(), Rows = rows.Count, Error = null, Running = false });
                return new SyncOutcome(true, $"{rows.Count} numbers read from CUCM.", rows.Count);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                Update(s => s with { Running = false });
                return new SyncOutcome(false, "The sync was cancelled.", 0);
            }
            catch (Exception e)
            {
                var message = e is AxlException or InvalidDataException or System.Data.Common.DbException
                    ? e.Message
                    : "The sync failed. See the service log.";
                Update(s => s with { Error = message, Running = false });
                return new SyncOutcome(false, message, 0);
            }
        }
        finally { _gate.Release(); }
    }

    private void Update(Func<SyncStatus, SyncStatus> change)
    {
        lock (_statusGate) _status = change(_status);
    }
}

/// <summary>Runs the sync every <c>SyncMinutes</c> minutes while that setting is above zero.</summary>
public sealed class DirectorySyncService : BackgroundService
{
    private readonly DirectorySync _sync;
    private readonly SettingsStore _settings;
    private readonly TimeProvider _clock;

    public DirectorySyncService(DirectorySync sync, SettingsStore settings, TimeProvider clock)
    {
        _sync = sync;
        _settings = settings;
        _clock = clock;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        try
        {
            do
            {
                if (IsDue()) await _sync.RunAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }

    private bool IsDue()
    {
        var minutes = _settings.Current.Axl.SyncMinutes;
        if (minutes <= 0) return false;

        var last = _sync.Status.LastAttemptUtc;
        return last is null || _clock.GetUtcNow() - last >= TimeSpan.FromMinutes(minutes);
    }
}
