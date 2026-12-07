using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading.Tasks;
using NovaCdr.Core.Cdr;
using NovaCdr.Core.Data;
using NovaCdr.Core.Numbering;

namespace NovaCdr;

public sealed class StorageNotConfiguredException : Exception
{
    public StorageNotConfiguredException() : base("The database connection is not set up.") { }
}

/// <summary>What the web API needs from the extension store. The SQL implementation is <see cref="SqlExtensionSource"/>.</summary>
public interface IExtensionSource
{
    Task<IReadOnlyDictionary<string, Extension>> GetAsync(IReadOnlyCollection<string> dns, CancellationToken ct);
    Task<IReadOnlyList<string>> FindDnsAsync(string? name, string? department, int max, CancellationToken ct);
    Task<IReadOnlyList<string>> DepartmentsAsync(CancellationToken ct);
}

/// <summary>What the web API needs from call storage. The SQL implementation is <see cref="SqlCallSource"/>.</summary>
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
    private IExtensionSource? _extensions;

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

    public IExtensionSource GetExtensionsAsync() => _extensions ??= new SqlExtensionSource(_settings.ConnectionString);
}

/// <summary>The SQL implementation of <see cref="IExtensionSource"/> using <see cref="ExtensionStore"/>.</summary>
public sealed class SqlExtensionSource : IExtensionSource
{
    private readonly ExtensionStore _store;

    public SqlExtensionSource(string connectionString) => _store = new ExtensionStore(connectionString);

    public async Task<IReadOnlyDictionary<string, Extension>> GetAsync(IReadOnlyCollection<string> dns, CancellationToken ct)
    {
        return await _store.GetAsync(dns, ct);
    }

    public async Task<IReadOnlyList<string>> FindDnsAsync(string? nameContains, string? department, int max, CancellationToken ct)
    {
        return await _store.FindDnsAsync(nameContains, department, max, ct);
    }

    public async Task<IReadOnlyList<string>> DepartmentsAsync(CancellationToken ct)
    {
        return await _store.DepartmentsAsync(ct);
    }
}

/// <summary>SQL implementation of <see cref="ICallSource"/> using the CdrStore.</summary>
public sealed class SqlCallSource : ICallSource
{
    private readonly StoreProvider _provider;

    public SqlCallSource(StoreProvider provider) => _provider = provider;

    public async Task<CallPage> SearchAsync(CallQuery query, NumberingSettings numbering, CancellationToken ct)
    {
        // For now, return an empty page - the actual SQL search is in NovaCdr.Core.
        // This is a placeholder that will be replaced with real implementation.
        return new CallPage(0, []);
    }
}