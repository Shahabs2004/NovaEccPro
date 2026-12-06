using System.Data.Common;
using NovaCdr.Core.Data;
using NovaCdr.Core.Import;
using NovaCdr.Core.Numbering;

namespace NovaCdr;

public sealed class StorageNotConfiguredException : Exception
{
    public StorageNotConfiguredException() : base("The database connection is not set up.") { }
}

/// <summary>What the web API needs from storage. The SQL implementation is <see cref="SqlCallSource"/>.</summary>
public interface ICallSource
{
    Task<CallPage> SearchAsync(CallQuery query, NumberingSettings numbering, CancellationToken ct);
}

/// <summary>
/// Gives out the store for the current connection string and creates the schema once per
/// connection string. A failed attempt is not remembered, so the next call tries again.
/// </summary>
public sealed class StoreProvider
{
    private readonly SettingsStore _settings;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string _readyFor = "";
    private CdrStore? _store;

    public StoreProvider(SettingsStore settings) => _settings = settings;

    public async Task<CdrStore> GetAsync(CancellationToken ct)
    {
        var connection = _settings.ConnectionString;
        if (connection.Length == 0) throw new StorageNotConfiguredException();

        await _gate.WaitAsync(ct);
        try
        {
            if (_store is null || _readyFor != connection)
            {
                var store = new CdrStore(connection);
                await store.EnsureSchemaAsync(ct);
                _store = store;
                _readyFor = connection;
            }

            return _store;
        }
        finally { _gate.Release(); }
    }
}

public sealed class SqlCallSource : ICallSource
{
    private readonly StoreProvider _stores;

    public SqlCallSource(StoreProvider stores) => _stores = stores;

    public async Task<CallPage> SearchAsync(CallQuery query, NumberingSettings numbering, CancellationToken ct) =>
        await (await _stores.GetAsync(ct)).SearchAsync(query, numbering, ct);
}

/// <summary>The newest scan outcome, readable from the status endpoint while scans run.</summary>
public sealed class ImportStatus
{
    public sealed record View(
        DateTimeOffset? LastScanUtc, int LastImported, int LastFailed, int LastWaiting,
        long TotalImported, long TotalFailed, string? LastError, DateTimeOffset? LastErrorUtc, bool Configured);

    private readonly object _gate = new();
    private DateTimeOffset? _lastScan, _lastErrorAt;
    private int _imported, _failed, _waiting;
    private long _totalImported, _totalFailed;
    private string? _error;
    private bool _configured;

    public void NotConfigured(DateTimeOffset now)
    {
        lock (_gate) { _configured = false; _lastScan = now; }
    }

    public void Scanned(ScanResult result, DateTimeOffset now)
    {
        lock (_gate)
        {
            _configured = true;
            _lastScan = now;
            (_imported, _failed, _waiting) = (result.Imported, result.Failed, result.Waiting);
            _totalImported += result.Imported;
            _totalFailed += result.Failed;
            _error = null;
        }
    }

    public void Failed(string message, DateTimeOffset now)
    {
        lock (_gate)
        {
            _configured = true;
            _lastScan = now;
            _error = message;
            _lastErrorAt = now;
        }
    }

    public View Snapshot()
    {
        lock (_gate)
            return new View(_lastScan, _imported, _failed, _waiting, _totalImported, _totalFailed, _error, _lastErrorAt, _configured);
    }
}

/// <summary>Runs one scan at a time, whoever asks. Errors are recorded, never thrown to the caller.</summary>
public sealed class ImportRunner
{
    private readonly Func<CancellationToken, Task<ScanResult?>> _scan;
    private readonly ImportStatus _status;
    private readonly TimeProvider _clock;
    private readonly ILogger? _log;
    private readonly SemaphoreSlim _one = new(1, 1);

    public ImportRunner(Func<CancellationToken, Task<ScanResult?>> scan, ImportStatus status, TimeProvider clock, ILogger? log = null)
    {
        _scan = scan;
        _status = status;
        _clock = clock;
        _log = log;
    }

    public async Task RunOnceAsync(CancellationToken ct)
    {
        await _one.WaitAsync(ct);
        try
        {
            var result = await _scan(ct);
            if (result is null) _status.NotConfigured(_clock.GetUtcNow());
            else _status.Scanned(result, _clock.GetUtcNow());
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            _log?.LogError(e, "CDR scan failed");
            _status.Failed(e is DbException ? "The database is not reachable: " + e.Message : e.Message, _clock.GetUtcNow());
        }
        finally { _one.Release(); }
    }
}

/// <summary>Builds the folder importer from the current settings and rebuilds it when they change.</summary>
public sealed class ImporterFactory
{
    private readonly SettingsStore _settings;
    private readonly StoreProvider _stores;
    private readonly TimeSpan _settle;
    private readonly TimeProvider _clock;
    private FolderImporter? _importer;
    private string _key = "";

    public ImporterFactory(SettingsStore settings, StoreProvider stores, TimeSpan settle, TimeProvider clock)
    {
        _settings = settings;
        _stores = stores;
        _settle = settle;
        _clock = clock;
    }

    /// <summary>Null while the service is not set up or has no connection string.</summary>
    public async Task<ScanResult?> ScanAsync(CancellationToken ct)
    {
        var settings = _settings.Current;
        if (!settings.IsSetUp || _settings.ConnectionString.Length == 0) return null;

        var store = await _stores.GetAsync(ct);
        var key = string.Join('|', _settings.ConnectionString, settings.IncomingFolder, settings.ArchiveFolder, settings.FailedFolder);
        if (_importer is null || key != _key)
        {
            _importer = new FolderImporter(
                new ImportFolders(settings.IncomingFolder, settings.ArchiveFolder, settings.FailedFolder),
                (name, records, token) => store.ImportAsync(name, records, token),
                _settle, _clock);
            _key = key;
        }

        return await _importer.ScanOnceAsync(ct);
    }
}

public sealed class ImportService : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan Settle = TimeSpan.FromSeconds(30);

    private readonly ImportRunner _runner;

    public ImportService(ImportRunner runner) => _runner = runner;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);
        try
        {
            do { await _runner.RunOnceAsync(stoppingToken); }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) { /* shutting down */ }
    }
}
