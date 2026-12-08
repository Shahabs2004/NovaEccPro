using System.Data.Common;
using NovaCdr.Core.Cdr;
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

    /// <summary>Rankings report: grouped rows for callers or called numbers.</summary>
    Task<RankPage> RankAsync(RankQuery query, NumberingSettings numbering, CancellationToken ct);

    /// <summary>Longest calls report: the longest answered calls, one row per call.</summary>
    Task<LongestPage> LongestAsync(RankQuery query, NumberingSettings numbering, CancellationToken ct);

    /// <summary>The number of matching rows, without reading them.</summary>
    Task<int> CountAsync(CallQuery query, NumberingSettings numbering, CancellationToken ct);

    /// <summary>Every matching row in the search order, read as the caller asks for them.</summary>
    IAsyncEnumerable<CdrRecord> StreamAsync(CallQuery query, NumberingSettings numbering, CancellationToken ct);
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
    private ExtensionStore? _extensions;

    public StoreProvider(SettingsStore settings) => _settings = settings;

    /// <summary>The connection string the store serves; throws via GetAsync when not configured.</summary>
    public string ConnectionString => _settings.ConnectionString;

    /// <summary>The extension directory in the same database; the schema is created first.</summary>
    public async Task<ExtensionStore> GetExtensionsAsync(CancellationToken ct)
    {
        await GetAsync(ct);
        var connection = _settings.ConnectionString;
        lock (_extensionsGate)
        {
            if (_extensions is null || _extensionsFor != connection)
            {
                _extensions = new ExtensionStore(connection);
                _extensionsFor = connection;
            }

            return _extensions;
        }
    }

    private readonly object _extensionsGate = new();
    private string _extensionsFor = "";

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

    public async Task<int> CountAsync(CallQuery query, NumberingSettings numbering, CancellationToken ct) =>
        await (await _stores.GetAsync(ct)).CountAsync(query, numbering, ct);

    public async IAsyncEnumerable<CdrRecord> StreamAsync(CallQuery query, NumberingSettings numbering,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var store = await _stores.GetAsync(ct);
        await foreach (var row in store.StreamAsync(query, numbering, ct).WithCancellation(ct))
            yield return row;
    }

    public async Task<RankPage> RankAsync(RankQuery query, NumberingSettings numbering, CancellationToken ct)
    {
        await _stores.GetAsync(ct);
        return await new RankStore(_stores.ConnectionString).GetRankingsAsync(query, numbering, ct);
    }

    public async Task<LongestPage> LongestAsync(RankQuery query, NumberingSettings numbering, CancellationToken ct)
    {
        await _stores.GetAsync(ct);
        return await new RankStore(_stores.ConnectionString).GetLongestAsync(query, numbering, ct);
    }
}

/// <summary>What the web API needs from the extension directory (names and departments of numbers).</summary>
public interface IExtensionSource
{
    /// <summary>The directory rows for these numbers; numbers that are not listed are left out.</summary>
    Task<IReadOnlyDictionary<string, Extension>> GetAsync(IReadOnlyCollection<string> dns, CancellationToken ct);

    /// <summary>Numbers whose name contains <paramref name="name"/> and whose department equals <paramref name="department"/>.</summary>
    Task<IReadOnlyList<string>> FindDnsAsync(string? name, string? department, int max, CancellationToken ct);

    Task<IReadOnlyList<string>> DepartmentsAsync(CancellationToken ct);

    Task<ExtensionPage> ListAsync(ExtensionFilter filter, CancellationToken ct);

    /// <summary>Stores the rows (all or none); a row with a problem throws <see cref="InvalidDataException"/>.</summary>
    Task<int> UpsertAsync(IReadOnlyList<Extension> rows, CancellationToken ct);

    Task<bool> DeleteAsync(string dn, CancellationToken ct);
}

public sealed class SqlExtensionSource : IExtensionSource
{
    private readonly StoreProvider _stores;

    public SqlExtensionSource(StoreProvider stores) => _stores = stores;

    public async Task<IReadOnlyDictionary<string, Extension>> GetAsync(IReadOnlyCollection<string> dns, CancellationToken ct) =>
        await (await _stores.GetExtensionsAsync(ct)).GetAsync(dns, ct);

    public async Task<IReadOnlyList<string>> FindDnsAsync(string? name, string? department, int max, CancellationToken ct) =>
        await (await _stores.GetExtensionsAsync(ct)).FindDnsAsync(name, department, max, ct);

    public async Task<IReadOnlyList<string>> DepartmentsAsync(CancellationToken ct) =>
        await (await _stores.GetExtensionsAsync(ct)).DepartmentsAsync(ct);

    public async Task<ExtensionPage> ListAsync(ExtensionFilter filter, CancellationToken ct) =>
        await (await _stores.GetExtensionsAsync(ct)).ListAsync(filter, ct);

    public async Task<int> UpsertAsync(IReadOnlyList<Extension> rows, CancellationToken ct) =>
        await (await _stores.GetExtensionsAsync(ct)).UpsertAsync(rows, ct);

    public async Task<bool> DeleteAsync(string dn, CancellationToken ct) =>
        await (await _stores.GetExtensionsAsync(ct)).DeleteAsync(dn, ct);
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
